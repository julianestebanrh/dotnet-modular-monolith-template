using ErrorOr;
using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.UnitTests.Files;

public sealed class PdfModelProviderTests
{
    [Fact]
    public async Task NonGenericBridge_PreservesTypedModelRequestAndCancellation()
    {
        var model = new TestModel("reference");
        var provider = new TestProvider(model.ToErrorOr());
        IPdfModelProvider port = provider;
        var request = new PdfModelRequest("invoice", "42", "request-1");
        using var cts = new CancellationTokenSource();

        var result = await port.GetModelAsync(request, cts.Token);

        result.IsError.Should().BeFalse();
        result.Value.Should().BeSameAs(model);
        provider.Request.Should().BeSameAs(request);
        provider.CancellationToken.Should().Be(cts.Token);
        provider.Calls.Should().Be(1);
        port.TemplateKey.Should().Be("billing.invoice");
    }

    [Fact]
    public async Task NonGenericBridge_PreservesAllProviderErrorsWithoutReadingValue()
    {
        List<Error> errors = [Error.NotFound("Owner.Missing", "Unavailable."), Error.Validation("Owner.Scope", "Not authorized.")];
        var provider = new TestProvider(errors);
        IPdfModelProvider port = provider;
        var request = new PdfModelRequest("invoice", "42", "request-2");

        var result = await port.GetModelAsync(request, CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.Errors.Should().Equal(errors);
        provider.Request.Should().BeSameAs(request);
        provider.Calls.Should().Be(1);
    }

    private sealed record TestModel(string Reference);

    private sealed class TestProvider(ErrorOr<TestModel> result) : IPdfModelProvider<TestModel>
    {
        public string TemplateKey => "billing.invoice";
        public PdfModelRequest? Request { get; private set; }
        public CancellationToken CancellationToken { get; private set; }
        public int Calls { get; private set; }

        public Task<ErrorOr<TestModel>> GetModelAsync(PdfModelRequest request, CancellationToken ct)
        {
            Request = request;
            CancellationToken = ct;
            Calls++;
            return Task.FromResult(result);
        }
    }
}
