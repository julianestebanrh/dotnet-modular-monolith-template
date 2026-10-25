using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using ModularMonolith.Modules.Certificates.Domain;
using ModularMonolith.Modules.Certificates.Domain.Enums;
using ModularMonolith.Modules.Certificates.Features.CreateCertificate;
using ModularMonolith.Modules.Certificates.Features.GetCertificate;
using ModularMonolith.Shared.Application.Pipeline;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Contracts.Events;
using ModularMonolith.Shared.Infrastructure.Outbox;
using ModularMonolith.Modules.Certificates.Infrastructure.Persistence;
using NSubstitute;

namespace ModularMonolith.UnitTests.Certificates;

public sealed class CertificateHandlerTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Create_CapturesCurrentUserAndAtomicallySavesExactGenerationReferences()
    {
        var save = new CaptureSave();
        await using var db = Context(save);
        var user = CurrentUser();
        var handler = new CreateCertificateCommandHandler(db, user, new FixedClock());

        var result = await handler.Handle(new CreateCertificateCommand("Ada Lovelace", "Achievement"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        save.Calls.Should().Be(1);
        save.AddedTypes.Should().BeEquivalentTo([typeof(Certificate), typeof(OutboxMessage)]);
        var certificate = db.Certificates.Local.Should().ContainSingle().Subject;
        certificate.Id.Should().Be(result.Value.CertificateId);
        certificate.UserId.Should().Be(user.UserId);
        certificate.RequesterEmail.Should().Be(user.Email);
        certificate.RecipientName.Should().Be("Ada Lovelace");
        certificate.Title.Should().Be("Achievement");
        certificate.Status.Should().Be(CertificateStatus.Requested);
        certificate.FileId.Should().BeNull();
        var message = db.OutboxMessages.Local.Should().ContainSingle().Subject;
        message.Type.Should().Be("files.generation-requested");
        message.OccurredOnUtc.Should().Be(Now);
        JsonSerializer.Deserialize<FileGenerationRequestedEvent>(message.Content).Should().Be(
            new FileGenerationRequestedEvent("certificates", "certificate", certificate.Id.ToString(), "certificate", $"certificate:{certificate.Id}"));
    }

    [Theory]
    [InlineData("", "Achievement", "RecipientName", "'Recipient Name' must not be empty.")]
    [InlineData(" ", "Achievement", "RecipientName", "'Recipient Name' must not be empty.")]
    [InlineData(null, "Achievement", "RecipientName", "'Recipient Name' must not be empty.")]
    [InlineData("Ada", "", "Title", "'Title' must not be empty.")]
    [InlineData("Ada", " ", "Title", "'Title' must not be empty.")]
    [InlineData("Ada", null, "Title", "'Title' must not be empty.")]
    public async Task Validation_RejectsMissingInputWithoutSaving(string? recipient, string? title, string code, string description)
    {
        var save = new CaptureSave();
        await using var db = Context(save);
        var handler = new ValidationCommandHandlerDecorator<CreateCertificateCommand, CreateCertificateResponse>(
            new CreateCertificateCommandHandler(db, CurrentUser(), new FixedClock()), [new CreateCertificateCommandValidator()]);

        var result = await handler.Handle(new CreateCertificateCommand(recipient!, title!), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.Errors.Should().ContainSingle().Which.Should().Be(Error.Validation(code, description));
        save.Calls.Should().Be(0);
        db.Certificates.Local.Should().BeEmpty();
        db.OutboxMessages.Local.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Validation_EnforcesMaximumLengthWithoutSaving(bool recipientTooLong)
    {
        var save = new CaptureSave();
        await using var db = Context(save);
        var handler = new ValidationCommandHandlerDecorator<CreateCertificateCommand, CreateCertificateResponse>(
            new CreateCertificateCommandHandler(db, CurrentUser(), new FixedClock()), [new CreateCertificateCommandValidator()]);
        var command = new CreateCertificateCommand(new string('r', recipientTooLong ? 201 : 200), new string('t', recipientTooLong ? 200 : 201));

        var result = await handler.Handle(command, CancellationToken.None);

        var property = recipientTooLong ? "RecipientName" : "Title";
        var display = recipientTooLong ? "Recipient Name" : "Title";
        result.Errors.Should().ContainSingle().Which.Should().Be(Error.Validation(property,
            $"The length of '{display}' must be 200 characters or fewer. You entered 201 characters."));
        save.Calls.Should().Be(0);
        db.Certificates.Local.Should().BeEmpty();
        db.OutboxMessages.Local.Should().BeEmpty();
    }

    [Fact]
    public async Task Validation_AcceptsMaximumLengthInput()
    {
        var save = new CaptureSave();
        await using var db = Context(save);
        var handler = new ValidationCommandHandlerDecorator<CreateCertificateCommand, CreateCertificateResponse>(
            new CreateCertificateCommandHandler(db, CurrentUser(), new FixedClock()), [new CreateCertificateCommandValidator()]);

        (await handler.Handle(new CreateCertificateCommand(new string('r', 200), new string('t', 200)), CancellationToken.None))
            .IsError.Should().BeFalse();
        save.Calls.Should().Be(1);
        db.Certificates.Local.Should().ContainSingle();
        db.OutboxMessages.Local.Should().ContainSingle();
    }

    [Fact]
    public async Task Create_InvalidCurrentUserReturnsDomainErrorWithoutSaving()
    {
        var save = new CaptureSave();
        await using var db = Context(save);
        var user = CurrentUser();
        user.UserId.Returns(Guid.Empty);

        var result = await new CreateCertificateCommandHandler(db, user, new FixedClock())
            .Handle(new CreateCertificateCommand("Ada", "Achievement"), CancellationToken.None);

        result.FirstError.Code.Should().Be("Certificates.InvalidRequest");
        save.Calls.Should().Be(0);
        db.Certificates.Local.Should().BeEmpty();
        db.OutboxMessages.Local.Should().BeEmpty();
    }

    [Theory]
    [InlineData(CertificateStatus.Requested)]
    [InlineData(CertificateStatus.Ready)]
    [InlineData(CertificateStatus.Failed)]
    public async Task Get_ReturnsOwnerStatusAndSnapshotWithoutTracking(CertificateStatus status)
    {
        await using var db = Context(new CaptureSave());
        var user = CurrentUser();
        var certificate = Certificate.Request(user.UserId, "Ada", "Achievement", user.Email).Value;
        if (status == CertificateStatus.Ready) certificate.MarkReady(Guid.NewGuid(), Now);
        if (status == CertificateStatus.Failed) certificate.MarkFailed(Now);
        db.Certificates = QuerySet([certificate]);

        var result = await new GetCertificateQueryHandler(db, user).Handle(new GetCertificateQuery(certificate.Id), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.Should().Be(new GetCertificateResponse(certificate.Id, status.ToString(), "Achievement", "Ada", certificate.CreatedAt));
        db.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task Get_UnknownAndOtherOwnersReturnIdenticalNotFound()
    {
        await using var db = Context(new CaptureSave());
        var user = CurrentUser();
        var certificate = Certificate.Request(Guid.NewGuid(), "Ada", "Achievement", "other@example.com").Value;
        db.Certificates = QuerySet([certificate]);
        var handler = new GetCertificateQueryHandler(db, user);

        var foreign = await handler.Handle(new GetCertificateQuery(certificate.Id), CancellationToken.None);
        var missing = await handler.Handle(new GetCertificateQuery(Guid.NewGuid()), CancellationToken.None);

        foreign.Errors.Should().ContainSingle().Which.Should().Be(Error.NotFound("Certificates.NotFound", "Certificate not found."));
        missing.Errors.Should().Equal(foreign.Errors);
        db.ChangeTracker.Entries().Should().BeEmpty();
    }

    internal static CertificatesModuleDbContext Context(SaveChangesInterceptor save) => new(
        new DbContextOptionsBuilder<CertificatesModuleDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=test;Password=test")
            .AddInterceptors(save).Options);

    internal static ICurrentUser CurrentUser()
    {
        var user = Substitute.For<ICurrentUser>();
        user.UserId.Returns(Guid.NewGuid());
        user.Email.Returns($"owner-{Guid.NewGuid():N}@example.com");
        user.IsAuthenticated.Returns(true);
        return user;
    }

    internal static DbSet<T> QuerySet<T>(IEnumerable<T> values) where T : class
    {
        var query = values.AsQueryable();
        var set = Substitute.For<DbSet<T>, IQueryable<T>>();
        ((IQueryable<T>)set).Provider.Returns(new AsyncProvider(query.Provider));
        ((IQueryable<T>)set).Expression.Returns(query.Expression);
        ((IQueryable<T>)set).ElementType.Returns(query.ElementType);
        ((IQueryable<T>)set).GetEnumerator().Returns(_ => query.GetEnumerator());
        return set;
    }

    private sealed class AsyncProvider(IQueryProvider inner) : IAsyncQueryProvider
    {
        public IQueryable CreateQuery(Expression expression) => inner.CreateQuery(expression);
        public IQueryable<TElement> CreateQuery<TElement>(Expression expression) => new AsyncQuery<TElement>(expression, this);
        public object? Execute(Expression expression) => inner.Execute(expression);
        public TResult Execute<TResult>(Expression expression) => inner.Execute<TResult>(expression);
        public TResult ExecuteAsync<TResult>(Expression expression, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var type = typeof(TResult).GenericTypeArguments[0];
            var value = inner.Execute(expression);
            return (TResult)typeof(Task).GetMethod(nameof(Task.FromResult), BindingFlags.Public | BindingFlags.Static)!
                .MakeGenericMethod(type).Invoke(null, [value])!;
        }
    }

    private sealed class AsyncQuery<T>(Expression expression, IQueryProvider provider) : IQueryable<T>
    {
        public Type ElementType => typeof(T);
        public Expression Expression => expression;
        public IQueryProvider Provider => provider;
        public IEnumerator<T> GetEnumerator() => provider.Execute<IEnumerable<T>>(expression).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal sealed class CaptureSave : SaveChangesInterceptor
    {
        public int Calls { get; private set; }
        public Type[] AddedTypes { get; private set; } = [];
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Calls++;
            AddedTypes = eventData.Context!.ChangeTracker.Entries().Where(e => e.State == EntityState.Added)
                .Select(e => e.Entity.GetType()).ToArray();
            return ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(AddedTypes.Length));
        }
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now);
    }
}
