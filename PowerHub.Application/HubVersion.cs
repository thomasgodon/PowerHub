using System.Reflection;

namespace PowerHub.Application;

/// <summary>
/// The version of the hub itself, as the build stamped it into the assembly: the release tag for a
/// released image, <c>0.0.0-unstable.g&lt;commit&gt;</c> for an unstable one (the Docker workflow
/// passes it as <c>dotnet publish -p:Version=…</c>), and <c>0.0.0-dev</c> for a local build
/// (<c>Directory.Build.props</c>).
/// </summary>
public static class HubVersion
{
    public static string Current { get; } = Read(typeof(HubVersion).Assembly);

    /// <summary>The informational version of an assembly, without its <c>+&lt;commit&gt;</c> build metadata.</summary>
    internal static string Read(Assembly assembly)
    {
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return Clean(informational) ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    internal static string? Clean(string? informationalVersion)
    {
        if (string.IsNullOrWhiteSpace(informationalVersion))
        {
            return null;
        }

        var metadata = informationalVersion.IndexOf('+');
        var version = metadata < 0 ? informationalVersion : informationalVersion[..metadata];
        return string.IsNullOrWhiteSpace(version) ? null : version.Trim();
    }
}
