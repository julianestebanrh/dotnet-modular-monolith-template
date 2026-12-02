namespace ModularMonolith.Modules.Files.Domain.Enums;

/// <summary>Failure classifications mapped to approved public messages, never free-form exception text.</summary>
public enum FileFailureCategory
{
    GenerationFailed,
    StorageFailed,
    TemplateFailed,
    TemplateNotFound,
    ModelUnavailable,
    RenderRejected,
    PdfServiceUnavailable,
    GenerationTimedOut
}
