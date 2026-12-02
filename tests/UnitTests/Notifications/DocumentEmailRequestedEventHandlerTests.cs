using ErrorOr;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModularMonolith.Modules.Notifications.Application;
using ModularMonolith.Modules.Notifications.EventHandlers;
using ModularMonolith.Modules.Notifications.Infrastructure;
using ModularMonolith.Shared.Application.Abstractions;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Contracts.Events;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace ModularMonolith.UnitTests.Notifications;

public sealed class DocumentEmailRequestedEventHandlerTests
{
    private const string Owner = "documents";
    private const string Email = "private@example.com";
    private const string Recipient = "Private Recipient";
    private const string FileName = "Private document.pdf";
    private const string Link = "https://example.com/documents?private=value&download=1";

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    public async Task Handle_WithinTotalLimit_AttachesAllBytesAndRendersAttachedText(long limit)
    {
        using var fixture = new Fixture(limit);
        var request = Request();
        var first = fixture.Ready(request.Files[0].FileId, [1, 2]);
        var second = fixture.Ready(request.Files[1].FileId, [3, 4, 5], "text/plain");

        await fixture.Handle(request);

        var message = fixture.Sent();
        message.To.Should().Be(Email);
        message.Subject.Should().Be(request.Subject);
        message.Attachments.Should().HaveCount(2);
        message.Attachments![0].Should().BeEquivalentTo(new EmailAttachment(FileName, "application/pdf", [1, 2]));
        message.Attachments[1].Should().BeEquivalentTo(new EmailAttachment("Second.txt", "text/plain", [3, 4, 5]));
        message.TextBody.Should().Contain("Your documents are attached.").And.Contain(FileName).And.Contain(Link);
        message.HtmlBody.Should().Contain("Your documents are attached.");
        first.CanRead.Should().BeFalse();
        second.CanRead.Should().BeFalse();
        fixture.AssertSafeLogs();
    }

    [Fact]
    public async Task Handle_WhenAStreamEndsBeforeItsDeclaredSize_SendsOnlyLink()
    {
        using var fixture = new Fixture(10);
        var request = Request();
        fixture.Metadata(request.Files[0].FileId, 5);
        fixture.Files.OpenReadAsync(Owner, request.Files[0].FileId, Arg.Any<CancellationToken>())
            .Returns((Stream)new MemoryStream([1, 2], writable: false));
        fixture.Ready(request.Files[1].FileId, [3, 4, 5], "text/plain");

        await fixture.Handle(request);

        fixture.AssertLinkOnly();
    }

    [Fact]
    public async Task Handle_OverTotalLimit_SendsOnlyLinkWithoutOpeningStreams()
    {
        using var fixture = new Fixture(4);
        var request = Request();
        fixture.Ready(request.Files[0].FileId, [1, 2]);
        fixture.Ready(request.Files[1].FileId, [3, 4, 5]);

        await fixture.Handle(request);

        fixture.AssertLinkOnly();
        await fixture.Files.DidNotReceiveWithAnyArgs().OpenReadAsync(default!, default, default);
    }

    [Fact]
    public async Task Handle_WithoutFilesRegistration_SendsOnlyLink()
    {
        using var fixture = new Fixture(registerFiles: false);

        await fixture.Handle(Request());

        fixture.AssertLinkOnly();
        fixture.Files.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_EmptyReferences_SendsOnlyLink()
    {
        using var fixture = new Fixture();

        await fixture.Handle(Request() with { Files = [] });

        fixture.AssertLinkOnly();
        fixture.Files.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData(FileAccessStatus.Pending)]
    [InlineData(FileAccessStatus.Processing)]
    [InlineData(FileAccessStatus.Failed)]
    public async Task Handle_NotReady_SendsOnlyLink(FileAccessStatus status)
    {
        using var fixture = new Fixture();
        var request = Request();
        fixture.Metadata(request.Files[0].FileId, 2, status);

        await fixture.Handle(request);

        fixture.AssertLinkOnly();
        await fixture.Files.DidNotReceiveWithAnyArgs().OpenReadAsync(default!, default, default);
    }

    [Fact]
    public async Task Handle_NotFound_SendsOnlyLink()
    {
        using var fixture = new Fixture();
        var request = Request();
        fixture.Files.GetMetadataAsync(Owner, request.Files[0].FileId, Arg.Any<CancellationToken>())
            .Returns(Error.NotFound("files.not_found", "Private missing file"));

        await fixture.Handle(request);

        fixture.AssertLinkOnly();
    }

    [Fact]
    public async Task Handle_OpenReadError_DiscardsEarlierAttachmentsAndDisposesStreams()
    {
        using var fixture = new Fixture();
        var request = Request();
        var first = fixture.Ready(request.Files[0].FileId, [1, 2]);
        fixture.Metadata(request.Files[1].FileId, 3);
        fixture.Files.OpenReadAsync(Owner, request.Files[1].FileId, Arg.Any<CancellationToken>())
            .Returns(Error.Failure("files.storage_unavailable", $"{Email} {Link} {FileName}"));

        await fixture.Handle(request);

        fixture.AssertLinkOnly();
        first.CanRead.Should().BeFalse();
    }

    [Theory]
    [InlineData(5, 2, 3)] // Longer than metadata, even though still below the threshold.
    [InlineData(5, 2, 6)] // Longer than the threshold.
    [InlineData(5, 3, 4)] // Aggregate actual bytes exceed the threshold.
    public async Task Handle_StreamExceedsDeclaredSizeOrLimit_SendsOnlyLink(long limit, long size, int actualSize)
    {
        using var fixture = new Fixture(limit);
        var request = Request();
        fixture.Ready(request.Files[0].FileId, [1, 2]);
        var stream = fixture.Ready(request.Files[1].FileId, new byte[actualSize]);
        fixture.Metadata(request.Files[1].FileId, size);

        await fixture.Handle(request);

        fixture.AssertLinkOnly();
        stream.CanRead.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_FilePortThrows_SendsOnlyLinkWithoutLoggingException(bool duringRead)
    {
        using var fixture = new Fixture();
        var request = Request();
        var error = new IOException($"{Email} {Link} {FileName} {Recipient}");
        if (duringRead)
        {
            fixture.Ready(request.Files[0].FileId, [1, 2]);
            fixture.Ready(request.Files[1].FileId, [3]);
            fixture.Files.OpenReadAsync(Owner, request.Files[0].FileId, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<ErrorOr<Stream>>(new UnreadableStream(error)));
        }
        else
        {
            fixture.Files.GetMetadataAsync(Owner, request.Files[0].FileId, Arg.Any<CancellationToken>())
                .ThrowsAsync(error);
        }

        await fixture.Handle(request);

        fixture.AssertLinkOnly();
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("/documents/download")]
    [InlineData("ftp://example.com/document")]
    public async Task Handle_InvalidDownloadUrl_ThrowsWithoutReadingOrSending(string url)
    {
        using var fixture = new Fixture();

        var action = () => fixture.Handle(Request() with { DownloadUrl = url });

        await action.Should().ThrowAsync<ArgumentException>();
        fixture.Sender.ReceivedCalls().Should().BeEmpty();
        fixture.Files.ReceivedCalls().Should().BeEmpty();
        fixture.AssertSafeLogs();
    }

    [Fact]
    public async Task Handle_HttpDownloadUrl_IsAccepted()
    {
        using var fixture = new Fixture(registerFiles: false);

        await fixture.Handle(Request() with { DownloadUrl = "http://example.com/documents" });

        fixture.Sent().TextBody.Should().Contain("http://example.com/documents");
    }

    [Fact]
    public async Task Handle_Cancellation_PropagatesWithoutSending()
    {
        using var fixture = new Fixture();
        var request = Request();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        fixture.Files.GetMetadataAsync(Owner, request.Files[0].FileId, cancellation.Token)
            .ThrowsAsync(new OperationCanceledException(cancellation.Token));

        var action = () => fixture.Handler.HandleAsync(request, cancellation.Token);

        await action.Should().ThrowAsync<OperationCanceledException>();
        fixture.Sender.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public void Module_RegistersDocumentHandlerExactlyOnceWithoutFileAccess()
    {
        using var provider = EmailTemplateTestServices.CreateProvider();
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetServices<IEventHandler<DocumentEmailRequestedEvent>>()
            .Should().ContainSingle().Which.Should().BeOfType<DocumentEmailRequestedEventHandler>();
        scope.ServiceProvider.GetService<IFileAccess>().Should().BeNull();
    }

    private static DocumentEmailRequestedEvent Request() => new(Owner, Email, Recipient, "Your documents",
        "Private message", [new(Guid.NewGuid(), FileName), new(Guid.NewGuid(), "Second.txt")], Link);

    private sealed class Fixture : IDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly ServiceProvider _fileProvider;
        private readonly SafeLogger _logger = new();
        public IFileAccess Files { get; } = Substitute.For<IFileAccess>();
        public IEmailSender Sender { get; } = Substitute.For<IEmailSender>();
        public DocumentEmailRequestedEventHandler Handler { get; }

        public Fixture(long limit = 10, bool registerFiles = true)
        {
            _provider = EmailTemplateTestServices.CreateProvider();
            var services = new ServiceCollection();
            if (registerFiles)
                services.AddSingleton(Files);
            _fileProvider = services.BuildServiceProvider();
            Handler = new DocumentEmailRequestedEventHandler(_fileProvider, Sender,
                _provider.GetRequiredService<IEmailComposer>(), Options.Create(new SmtpSettings { AttachmentMaxBytes = limit }), _logger);
        }

        public Task Handle(DocumentEmailRequestedEvent request) => Handler.HandleAsync(request, CancellationToken.None);

        public void Metadata(Guid id, long size, FileAccessStatus status = FileAccessStatus.Ready, string contentType = "application/pdf") =>
            Files.GetMetadataAsync(Owner, id, Arg.Any<CancellationToken>()).Returns(new FileMetadata(id, "document", "owner-id",
                contentType, size, null, status, null, null, DateTime.UnixEpoch, DateTime.UnixEpoch));

        public MemoryStream Ready(Guid id, byte[] content, string contentType = "application/pdf")
        {
            Metadata(id, content.Length, contentType: contentType);
            var stream = new MemoryStream(content, writable: false);
            Files.OpenReadAsync(Owner, id, Arg.Any<CancellationToken>()).Returns((Stream)stream);
            return stream;
        }

        public EmailMessage Sent()
        {
            var calls = Sender.ReceivedCalls().ToArray();
            calls.Should().ContainSingle();
            return (EmailMessage)calls[0].GetArguments()[0]!;
        }

        public void AssertLinkOnly()
        {
            var message = Sent();
            message.Attachments.Should().BeNullOrEmpty();
            message.To.Should().Be(Email);
            message.Subject.Should().Be("Your documents");
            message.TextBody.Should().Contain(Link).And.Contain("Download your documents using the link below.")
                .And.NotContain("Your documents are attached.");
            message.HtmlBody.Should().Contain("Download your documents using the link below.")
                .And.NotContain("Your documents are attached.");
            AssertSafeLogs();
        }

        public void AssertSafeLogs()
        {
            foreach (var sensitive in new[] { Email, Recipient, FileName, "Second.txt", Link, "Private message" })
                _logger.Messages.Should().NotContain(message => message.Contains(sensitive, StringComparison.Ordinal));
            _logger.Exceptions.Should().OnlyContain(exception => exception == null);
        }

        public void Dispose()
        {
            _fileProvider.Dispose();
            _provider.Dispose();
        }
    }

    private sealed class UnreadableStream(IOException exception) : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(exception);
    }

    private sealed class SafeLogger : ILogger<DocumentEmailRequestedEventHandler>
    {
        public List<string> Messages { get; } = [];
        public List<Exception?> Exceptions { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
            Exceptions.Add(exception);
        }
    }
}
