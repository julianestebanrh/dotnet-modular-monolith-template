using System.Reflection;

namespace ModularMonolith.Modules.Administration;

/// <summary>Marker class for NetArchTest assembly scanning.</summary>
public static class AssemblyReference
{
    public static readonly Assembly Assembly = typeof(AssemblyReference).Assembly;
}
