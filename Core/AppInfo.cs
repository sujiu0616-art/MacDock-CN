namespace MacDock.Core;

/// <summary>The product's name/version/repository as the user sees it (one place, in case it changes again).</summary>
internal static class AppInfo
{
    public const string Name = "MacDock";
    public const string RepositoryUrl = "https://github.com/sujiu0616-art/MacDock-CN";
    public const string LatestManifestUrl = RepositoryUrl + "/releases/latest/download/latest.json";

    public static string Version =>
        typeof(AppInfo).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion.Split('+')[0] ?? "1.0.0";
}
