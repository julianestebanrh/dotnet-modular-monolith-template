using ErrorOr;

namespace ModularMonolith.Modules.Example.Shared;

public static class ItemErrors
{
    public static readonly Error NotFound =
        Error.NotFound("Item.NotFound", "The requested item was not found.");

    public static readonly Error Unauthorized =
        Error.Unauthorized("Item.Unauthorized", "You are not authorized to access this item.");
}
