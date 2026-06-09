using ErrorOr;
using Microsoft.EntityFrameworkCore;
using ModularMonolith.Modules.Example.Domain.ValueObjects;
using ModularMonolith.Modules.Example.Infrastructure.Persistence;
using ModularMonolith.Modules.Example.Shared;
using ModularMonolith.Shared.Application.Abstractions;

namespace ModularMonolith.Modules.Example.Features.DeleteItem;

internal sealed class DeleteItemCommandHandler(
    ExampleModuleDbContext dbContext) : ICommandHandler<DeleteItemCommand, Success>
{
    public async Task<ErrorOr<Success>> Handle(DeleteItemCommand command, CancellationToken ct)
    {
        // UserIsolation filter applies automatically — only the owning user's items are visible.
        // SoftDelete filter also applies — already-deleted items return null.
        var item = await dbContext.Items
            .FirstOrDefaultAsync(i => i.Id == ItemId.From(command.ItemId), ct);

        if (item is null)
            return ItemErrors.NotFound;

        item.Delete();

        await dbContext.SaveChangesAsync(ct);

        return Result.Success;
    }
}
