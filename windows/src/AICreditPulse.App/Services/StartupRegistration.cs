using Microsoft.Win32;

namespace AICreditPulse.App.Services;

/// <summary>
/// "Start with Windows" through the per-user Run key. This is the no-elevation
/// equivalent of SMAppService on macOS; Windows 11 also surfaces it under
/// Settings → Apps → Startup. The installer writes the same value.
/// </summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ValueName = "AI CreditPulse";

    public static string ExecutablePath =>
        Environment.ProcessPath ?? System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? "";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
                if (key?.GetValue(ValueName) is not string value || value.Length == 0) return false;

                // Windows Settings → Apps → Startup records a disable in
                // StartupApproved while leaving the Run value in place. Even
                // first byte = enabled, odd = disabled; absent = enabled.
                using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: false);
                if (approved?.GetValue(ValueName) is byte[] state && state.Length > 0)
                {
                    return (state[0] & 1) == 0;
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public static bool Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (key is null) return false;
            if (enabled)
            {
                if (string.IsNullOrEmpty(ExecutablePath)) return false;
                key.SetValue(ValueName, $"\"{ExecutablePath}\" --autostart");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            // Clear a previous Windows-Settings override so the app's toggle and
            // the OS startup page agree immediately.
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
            approved?.DeleteValue(ValueName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
