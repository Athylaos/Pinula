using System.Runtime.CompilerServices;

using Mapster;

using Pinula.API.Services;

namespace Pinula.API.Tests.TestHelpers;

internal static class MappingSetup
{
    [ModuleInitializer]
    internal static void Initialize() => TypeAdapterConfig.GlobalSettings.Apply(new MappingConfig());
}
