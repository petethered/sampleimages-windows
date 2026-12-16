using System.Runtime.InteropServices;
using Capture.Core;

namespace Capture.App.Platform;

/// <summary>
/// Whether this process runs with a package identity. Only Capture.Share.exe should: if Capture.exe or a
/// Velopack hook did, the next update couldn't re-register the share package (0x80073D02), so they check.
/// </summary>
public static partial class PackageIdentity
{
    const int ErrorInsufficientBuffer = 122;

    /// <summary>This process's package full name, or null without a package identity.</summary>
    public static string? Current()
    {
        var length = 0;
        // AppModelErrorNoPackage without an identity; ErrorInsufficientBuffer with one, giving the length.
        if (GetCurrentPackageFullName(ref length, 0) != ErrorInsufficientBuffer) return null;
        var buffer = Marshal.AllocHGlobal(length * sizeof(char));
        try { return GetCurrentPackageFullName(ref length, buffer) == 0 ? Marshal.PtrToStringUni(buffer) : null; }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>Logs a loud error when <paramref name="identity"/> is set; true if it did.</summary>
    public static bool WarnIfPackaged(string? identity, string who)
    {
        if (identity is null) return false;
        Log.Error("{Who} runs with the share package's identity ({Package}): the next update can't re-register the share target",
            Log.Public(who), Log.Public(identity));
        return true;
    }

    [LibraryImport("kernel32.dll")]
    private static partial int GetCurrentPackageFullName(ref int packageFullNameLength, nint packageFullName);
}
