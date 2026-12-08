using System.Runtime.InteropServices;
using System.Text;

namespace Stapel.Client;

/// <summary>
/// Are we running from the MSIX package (Microsoft Store) or from the classic MSI install?
/// Packaged: autostart comes from the manifest's startup task, updates come from the Store, and the
/// printer is set up by the app itself (an MSIX can't run install-time scripts).
/// </summary>
public static class PackageInfo
{
    private const int AppModelErrorNoPackage = 15700;

    public static bool IsPackaged { get; } = Detect();

    private static bool Detect()
    {
        try
        {
            int len = 0;
            var rc = GetCurrentPackageFullName(ref len, null);
            return rc != AppModelErrorNoPackage;
        }
        catch
        {
            return false;                                   // API missing (very old Windows) = not packaged
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, StringBuilder? packageFullName);
}
