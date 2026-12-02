using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModularMonolith.Modules.Notifications;

namespace ModularMonolith.UnitTests.Notifications;

internal static class EmailTemplateTestServices
{
    public static ServiceProvider CreateProvider() => new ServiceCollection()
        .AddLogging()
        .AddNotificationsModule(new ConfigurationBuilder().Build())
        .BuildServiceProvider();
}
