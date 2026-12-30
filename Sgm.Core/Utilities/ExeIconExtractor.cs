using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;

namespace Sgm.Core.Utilities;

public static partial class ExeIconExtractor
{
    private const int Size = 256;

    [LibraryImport("user32.dll", EntryPoint = "PrivateExtractIconsW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PrivateExtractIcons(string file, int index, int cx, int cy,
        out nint icon, out uint id, uint count, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);

    /// <summary>The executable's first icon, or null when it has none.</summary>
    public static Bitmap? Extract(string exe)
    {
        if (exe.Length == 0 || !File.Exists(exe))
            return null;

        nint handle = 0;
        try
        {
            var count = PrivateExtractIcons(exe, 0, Size, Size, out handle, out _, 1, 0);
            if (count is 0 or uint.MaxValue || handle == 0)
                return null;
            using var icon = Icon.FromHandle(handle);
            return icon.ToBitmap();
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException)
        {
            return null;
        }
        finally
        {
            if (handle != 0)
                DestroyIcon(handle);
        }
    }
}
