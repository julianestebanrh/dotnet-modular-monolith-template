using Mapster;
using ModularMonolith.Modules.Example.Domain;

namespace ModularMonolith.Modules.Example.Features.GetItems;

internal sealed class ItemMappingConfig : IRegister
{
    public void Register(TypeAdapterConfig config)
    {
        config.NewConfig<Item, ItemSummaryDto>()
            .Map(dest => dest.Id, src => src.Id.Value);
    }
}
