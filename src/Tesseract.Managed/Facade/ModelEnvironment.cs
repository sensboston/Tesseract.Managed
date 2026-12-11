// The .NET facade (layer 2): what OcrModelStore asks the machine. No counterpart in upstream.
using System;
using System.IO;

namespace Tesseract;

// The environment of the lookup: variables, the folder of the application and the default cache. The tests give their own,
// so that they never depend on the paths of the real machine.
internal interface IModelEnvironment
{
    // The folder of the application (where the models of the packages are, in the subfolder tessdata).
    string AppBaseDirectory { get; }

    // The per-user folder that is writable and gets the downloads.
    string DefaultCacheDirectory { get; }

    string? GetVariable(string name);
}

internal sealed class SystemModelEnvironment : IModelEnvironment
{
    internal static readonly SystemModelEnvironment Instance = new SystemModelEnvironment();

    private SystemModelEnvironment()
    {
    }

    public string AppBaseDirectory => AppContext.BaseDirectory;

    public string DefaultCacheDirectory
    {
        get
        {
            string root;
            string leaf = "Tesseract.Managed";
            if (OperatingSystem.IsMacOS())
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                root = string.IsNullOrEmpty(home) ? string.Empty : Path.Combine(home, "Library", "Application Support");
            }
            else if (OperatingSystem.IsWindows())
            {
                root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            }
            else
            {
                leaf = "tesseract-managed";
                string? xdg = GetVariable("XDG_DATA_HOME");
                if (!string.IsNullOrEmpty(xdg) && Path.IsPathRooted(xdg))
                {
                    root = xdg;
                }
                else
                {
                    string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    root = string.IsNullOrEmpty(home) ? string.Empty : Path.Combine(home, ".local", "share");
                }
            }
            if (string.IsNullOrEmpty(root))
            {
                root = Path.GetTempPath();
            }
            return Path.Combine(root, leaf, "tessdata");
        }
    }

    public string? GetVariable(string name)
    {
        return Environment.GetEnvironmentVariable(name);
    }
}
