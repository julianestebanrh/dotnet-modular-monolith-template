using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Api.Middleware;
using ModularMonolith.Shared.Application.Ports;
using ModularMonolith.Shared.Application.Idempotency;
using NSubstitute;

namespace ModularMonolith.UnitTests.Middleware;

public sealed class IdempotencyKeyMiddlewareTests
{
    [Theory]
    [InlineData("PUT", "?x=1", "one", "alice")]
    [InlineData("POST", "?x=2", "one", "alice")]
    [InlineData("POST", "?x=1", "two", "alice")]
    [InlineData("POST", "?x=1", "one", "bob")]
    public async Task LegacyReplay_DifferentRequestScope_DoesNotReplay(
        string method, string query, string body, string user)
    {
        var (middleware, calls) = CreateMiddleware();
        var key = Guid.NewGuid().ToString();
        await middleware.InvokeAsync(Request("POST", "?x=1", "one", "alice", key));
        var second = Request(method, query, body, user, key);
        await middleware.InvokeAsync(second);
        calls().Should().Be(2);
        second.Response.Headers.Should().NotContainKey("Idempotent-Replayed");
        ReadBody(second).Should().Be("response-2");
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    public async Task LegacyReplay_SameRequest_PreservesBodyStatusAndMetadata(string method)
    {
        var (middleware, calls) = CreateMiddleware();
        var key = Guid.NewGuid().ToString();
        var first = Request(method, "", "one", "alice", key);
        var second = Request(method, "", "one", "alice", key);
        await middleware.InvokeAsync(first);
        await middleware.InvokeAsync(second);
        calls().Should().Be(1);
        second.Response.StatusCode.Should().Be(201);
        ReadBody(second).Should().Be(ReadBody(first));
        second.Response.ContentType.Should().Be(first.Response.ContentType);
        second.Response.Headers.Location.ToString().Should().Be("/created/1");
        second.Response.Headers["Idempotent-Replayed"].ToString().Should().Be("true");
    }

    [Fact]
    public async Task LegacyReplay_AuthResponse_IsNeverCached()
    {
        var (middleware, calls) = CreateMiddleware();
        var key = Guid.NewGuid().ToString();
        for (var i = 0; i < 2; i++)
        {
            var context = Request("POST", "", "credentials", "alice", key);
            context.Request.Path = "/api/v1/auth/login";
            await middleware.InvokeAsync(context);
        }
        calls().Should().Be(2);
    }

    [Fact]
    public async Task LegacyReplay_AnonymousResponse_IsNeverCached()
    {
        var (middleware, calls) = CreateMiddleware();
        var key = Guid.NewGuid().ToString();
        for (var i = 0; i < 2; i++)
        {
            var context = Request("POST", "", "one", "alice", key);
            context.User = new ClaimsPrincipal();
            await middleware.InvokeAsync(context);
        }
        calls().Should().Be(2);
    }

    [Fact]
    public async Task MissingKey_PreservesUncachedBehaviorAndRequestBody()
    {
        var (middleware, calls) = CreateMiddleware();
        for (var i = 0; i < 2; i++)
        {
            var context = Request("POST", "", "one", "alice", null);
            await middleware.InvokeAsync(context);
            context.Response.StatusCode.Should().Be(201);
        }
        calls().Should().Be(2);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000,00000000-0000-0000-0000-000000000000")]
    public async Task InvalidKey_IsRejectedWithoutCallingNext(string key)
    {
        var (middleware, calls) = CreateMiddleware();
        var context = Request("POST", "", "one", "alice", key);
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        context.RequestServices = services;
        await middleware.InvokeAsync(context);
        context.Response.StatusCode.Should().Be(422);
        ReadBody(context).Should().Contain("The Idempotency-Key header must be a valid GUID.");
        calls().Should().Be(0);
    }

    [Fact]
    public async Task LegacyReplay_NonSuccess_IsNotCached()
    {
        var cache = MemoryCache();
        var calls = 0;
        var middleware = new IdempotencyKeyMiddleware(context =>
        {
            calls++;
            context.Response.StatusCode = 400;
            return context.Response.WriteAsync("rejected");
        }, cache);
        var key = Guid.NewGuid().ToString();
        for (var i = 0; i < 2; i++)
        {
            var context = Request("POST", "", "one", "alice", key);
            await middleware.InvokeAsync(context);
            ReadBody(context).Should().Be("rejected");
        }
        calls.Should().Be(2);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("DELETE")]
    public async Task NonParticipatingMethods_PreservePassThrough(string method)
    {
        var (middleware, calls) = CreateMiddleware();
        var context = Request(method, "", "one", "alice", "invalid");
        await middleware.InvokeAsync(context);
        calls().Should().Be(1);
        ReadBody(context).Should().Be("response-1");
    }

    [Fact]
    public async Task OwnerOptedEndpoint_BypassesLegacyEvenWithInvalidKey()
    {
        var (middleware, calls) = CreateMiddleware();
        var context = Request("POST", "", "one", "alice", "invalid");
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask,
            new EndpointMetadataCollection(new OwnerIdempotencyMetadata("owner.create.v1")), "test"));
        await middleware.InvokeAsync(context);
        calls().Should().Be(1);
        ReadBody(context).Should().Be("response-1");
        context.Response.Headers.Should().NotContainKey("Idempotent-Replayed");
    }

    [Theory]
    [InlineData("Set-Cookie", "session=value")]
    [InlineData("Cache-Control", "no-store")]
    public async Task SensitiveResponseMetadata_PreventsLegacyCaching(string header, string value)
    {
        var calls = 0;
        var middleware = new IdempotencyKeyMiddleware(context =>
        {
            calls++;
            context.Response.Headers[header] = value;
            return context.Response.WriteAsync("private-response");
        }, MemoryCache());
        var key = Guid.NewGuid().ToString();
        for (var i = 0; i < 2; i++)
        {
            var context = Request("POST", "", "one", "alice", key);
            await middleware.InvokeAsync(context);
            ReadBody(context).Should().Be("private-response");
        }
        calls.Should().Be(2);
    }

    [Fact]
    public async Task OversizedRequest_IsUncachedAndBodyIsPreserved()
    {
        var calls = 0;
        var body = new string('x', 65_537);
        var middleware = new IdempotencyKeyMiddleware(async context =>
        {
            calls++;
            using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
            (await reader.ReadToEndAsync()).Should().Be(body);
            await context.Response.WriteAsync("large-response");
        }, MemoryCache());
        var key = Guid.NewGuid().ToString();
        for (var i = 0; i < 2; i++)
        {
            var context = Request("POST", "", body, "alice", key);
            await middleware.InvokeAsync(context);
            ReadBody(context).Should().Be("large-response");
        }
        calls.Should().Be(2);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(65_536)]
    [InlineData(65_537)]
    [InlineData(200_000)]
    public async Task UnknownLengthRequest_BypassesCacheWithoutBufferingOrDownstreamDiskSpill(int length)
    {
        var body = new string('x', length);
        var calls = 0;
        var cache = MemoryCache();
        var middleware = new IdempotencyKeyMiddleware(async context =>
        {
            calls++;
            using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
            (await reader.ReadToEndAsync()).Should().Be(body);
            if (context.Request.Body is Microsoft.AspNetCore.WebUtilities.FileBufferingReadStream buffered)
                buffered.InMemory.Should().BeTrue("downstream reads must not spill the request body to disk");
            context.Response.StatusCode = 201;
            await context.Response.WriteAsync("uncached-response");
        }, cache);
        var key = Guid.NewGuid().ToString();
        for (var i = 0; i < 2; i++)
        {
            var context = Request("POST", "", body, "alice", key);
            await using var original = new NonSeekableReadStream(Encoding.UTF8.GetBytes(body));
            context.Request.Body = original;
            context.Request.ContentLength = null;
            try
            {
                await middleware.InvokeAsync(context);
                context.Request.Body.Should().BeSameAs(original);
                context.Response.StatusCode.Should().Be(201);
                ReadBody(context).Should().Be("uncached-response");
                context.Response.Headers.Should().NotContainKey("Idempotent-Replayed");
            }
            finally
            {
                await context.Request.Body.DisposeAsync();
            }
        }
        calls.Should().Be(2);
        cache.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData(128, 201, 1)]
    [InlineData(129, 422, 0)]
    public async Task OtherwiseValidGuid_EnforcesExactLengthBoundary(int length, int status, int expectedCalls)
    {
        var (middleware, calls) = CreateMiddleware();
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = Request("POST", "", "one", "alice", new string(' ', length - 36) + Guid.NewGuid().ToString("D"));
        context.RequestServices = services;
        await middleware.InvokeAsync(context);
        context.Response.StatusCode.Should().Be(status);
        calls().Should().Be(expectedCalls);
    }

    [Fact]
    public async Task RepeatedHeader_IsRejectedWithoutCallingNext()
    {
        var (middleware, calls) = CreateMiddleware();
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = Request("POST", "", "one", "alice", null);
        context.RequestServices = services;
        context.Request.Headers["Idempotency-Key"] = new[] { Guid.NewGuid().ToString(), Guid.NewGuid().ToString() };
        await middleware.InvokeAsync(context);
        context.Response.StatusCode.Should().Be(422);
        ReadBody(context).Should().Contain("The Idempotency-Key header must be a valid GUID.");
        calls().Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyReplay_CacheReadOrWriteFailure_StillExecutesAndDeliversResponse(bool failWrite)
    {
        var cache = MemoryCache();
        if (failWrite)
            cache.SetAsync(Arg.Any<string>(), Arg.Any<IdempotencyEntry>(), Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
                .Returns(_ => Task.FromException(new InvalidOperationException("private-cache-error")));
        else
            cache.GetAsync<IdempotencyEntry>(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(_ => Task.FromException<IdempotencyEntry?>(new InvalidOperationException("private-cache-error")));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        ModularMonolith.Shared.Infrastructure.Extensions.CacheServiceExtensions.AddCacheInfrastructure(
            services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        services.AddSingleton(cache);
        using var provider = services.BuildServiceProvider();
        var calls = 0;
        RequestDelegate next = async context =>
        {
            calls++;
            context.Response.StatusCode = 201;
            context.Response.ContentType = "text/plain";
            context.Response.Headers.Location = "/created/1";
            await context.Response.WriteAsync("normal-response");
        };
        // Exercise conventional middleware activation, including keyed constructor injection.
        var app = new Microsoft.AspNetCore.Builder.ApplicationBuilder(provider);
        app.UseMiddleware<IdempotencyKeyMiddleware>();
        app.Run(next);
        var pipeline = app.Build();
        var key = Guid.NewGuid().ToString();
        for (var i = 0; i < 2; i++)
        {
            var context = Request("POST", "", "one", "alice", key);
            await pipeline(context);
            context.Response.StatusCode.Should().Be(201);
            ReadBody(context).Should().Be("normal-response");
            context.Response.ContentType.Should().Be("text/plain");
            context.Response.Headers.Location.ToString().Should().Be("/created/1");
            context.Response.Headers.Should().NotContainKey("Idempotent-Replayed");
        }
        calls.Should().Be(2);
    }

    private static (IdempotencyKeyMiddleware Middleware, Func<int> Calls) CreateMiddleware()
    {
        var calls = 0;
        var middleware = new IdempotencyKeyMiddleware(async context =>
        {
            using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
            (await reader.ReadToEndAsync()).Should().NotBeEmpty();
            calls++;
            context.Response.StatusCode = 201;
            context.Response.ContentType = "text/plain; charset=utf-8";
            context.Response.Headers.Location = "/created/1";
            await context.Response.WriteAsync($"response-{calls}");
        }, MemoryCache());
        return (middleware, () => calls);
    }

    private static ICacheService MemoryCache()
    {
        var entries = new Dictionary<string, IdempotencyEntry>();
        var cache = Substitute.For<ICacheService>();
        cache.GetAsync<IdempotencyEntry>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => entries.GetValueOrDefault(call.ArgAt<string>(0)));
        cache.SetAsync(Arg.Any<string>(), Arg.Any<IdempotencyEntry>(), Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                entries[call.ArgAt<string>(0)] = call.ArgAt<IdempotencyEntry>(1);
                return Task.CompletedTask;
            });
        return cache;
    }

    private static DefaultHttpContext Request(string method, string query, string body, string user, string? key)
    {
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", user)], "test"));
        context.Request.Method = method;
        context.Request.Path = "/api/v1/legacy";
        context.Request.QueryString = new QueryString(query);
        var bytes = Encoding.UTF8.GetBytes(body);
        context.Request.Body = new MemoryStream(bytes);
        context.Request.ContentLength = bytes.Length;
        context.Response.Body = new MemoryStream();
        if (key is not null) context.Request.Headers["Idempotency-Key"] = key;
        return context;
    }

    private static string ReadBody(HttpContext context) =>
        Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());

    private sealed class NonSeekableReadStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream _inner = new(bytes);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.ReadAsync(buffer, cancellationToken);
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
