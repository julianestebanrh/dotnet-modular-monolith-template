namespace ModularMonolith.Modules.Example.Domain.Enums;

public enum ItemStatus
{
    Active,
    Deleted,
#if (Saga)
    PendingReview,
    Published
#endif
}
