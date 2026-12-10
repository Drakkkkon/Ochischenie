using System.Diagnostics;
using System.IO;

namespace MoeOchistka;

/// <summary>Открывает проводник на выбранном объекте. Единственное место (кроме обновления), где запускается процесс.</summary>
public static class Reveal
{
    public static bool Show(string path)
    {
        try
        {
            string args;
            if (path == "::recycle") args = "shell:RecycleBinFolder";
            else
            {
                if (string.IsNullOrWhiteSpace(path) || path.Contains('"') || path.Contains('\n')) return false;
                var full = Path.GetFullPath(path);
                if (Directory.Exists(full)) args = "\"" + full + "\"";
                else if (File.Exists(full)) args = "/select,\"" + full + "\"";
                else
                {
                    var parent = Path.GetDirectoryName(full);
                    if (parent == null || !Directory.Exists(parent)) return false;
                    args = "\"" + parent + "\"";
                }
            }

            var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
