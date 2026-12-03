using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Certificates.Features.CreateCertificate;

public sealed record CreateCertificateCommand(string RecipientName, string Title) : ICommand<CreateCertificateResponse>;
