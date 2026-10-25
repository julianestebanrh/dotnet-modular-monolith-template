using ModularMonolith.Shared.Application.Ports;

namespace ModularMonolith.Modules.Certificates.Pdf;

internal sealed class CertificatePdfTemplate : IPdfTemplate
{
    public string OwnerModule => "certificates";
    public string Key => "certificate";
    public int Version => 1;
    public Type ModelType => typeof(CertificateModel);
    public IReadOnlyList<PdfAsset> Assets => [];
    public PdfPageOptions? Page => null;
    public string HtmlSource => """
        <!doctype html>
        <html lang="en">
        <head>
          <meta charset="utf-8">
          <title>Certificate</title>
          <style>
            body { font-family: serif; text-align: center; color: #172b4d; padding: 2rem; }
            main { border: 3px double #172b4d; padding: 3rem 2rem; }
            h1 { font-size: 2rem; }
            .recipient { font-size: 1.8rem; font-weight: bold; }
          </style>
        </head>
        <body><main>
          <h1>{{ Model.Title }}</h1>
          <p>This certificate is presented to</p>
          <p class="recipient">{{ Model.RecipientName }}</p>
          <p>Issued on {{ Model.IssuedOn }}</p>
        </main></body>
        </html>
        """;
}
