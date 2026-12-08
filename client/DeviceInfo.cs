using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Stapel.Client;

/// <summary>Who/what this laptop is, for the heartbeat (online/offline list in the LevelPrint admin).</summary>
public static class DeviceInfo
{
    /// <summary>
    /// Stable id for this Windows installation: SHA-256 of the MachineGuid (hashed, so the raw machine id
    /// never leaves the laptop), first 32 hex chars. Falls back to the machine name.
    /// </summary>
    public static string DeviceId { get; } = ComputeDeviceId();

    public static string MachineName => Environment.MachineName;

    public static string WindowsUser =>
        string.IsNullOrEmpty(Environment.UserDomainName) ? Environment.UserName : $"{Environment.UserDomainName}\\{Environment.UserName}";

    public static string OsVersion => RuntimeInformation.OSDescription;

    public static string ClientVersion { get; } =
        typeof(DeviceInfo).Assembly.GetName().Version?.ToString() ?? "0.0.0.0";

    private static string ComputeDeviceId()
    {
        string seed;
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            seed = key?.GetValue("MachineGuid") as string ?? Environment.MachineName;
        }
        catch
        {
            seed = Environment.MachineName;
        }
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("LevelPrint:" + seed));
        return Convert.ToHexString(hash)[..32].ToLowerInvariant();
    }
}
