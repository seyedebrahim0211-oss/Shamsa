using System.IO;
using System.Runtime.CompilerServices;
using Shamsa.Services;

namespace Shamsa.Tests;

/// <summary>Tests never read or write the settings, lists and log of the installed app.</summary>
internal static class TestIsolation
{
    [ModuleInitializer]
    internal static void UseOwnDataFolder()
    {
        string dir = Directory.CreateTempSubdirectory("negar-tests-").FullName;
        AppPaths.DataDir = dir;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        };
    }
}
