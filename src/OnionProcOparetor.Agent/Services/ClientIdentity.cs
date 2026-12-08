using Microsoft.Win32;

namespace OnionProcOparetor.Agent.Services;

public static class ClientIdentity
{
    private const string RegistryPath = @"SOFTWARE\OnionProcOparetor";
    private const string GuidValueName = "ClientGuid";

    public static string GetOrCreateClientGuid()
    {
        // อ่านแบบ read-only ก่อน (ไม่ต้องใช้สิทธิ์เขียน) เขียนก็ต่อเมื่อยังไม่มี guid เท่านั้น
        using (var readKey = Registry.LocalMachine.OpenSubKey(RegistryPath, writable: false))
        {
            var current = readKey?.GetValue(GuidValueName) as string;
            if (!string.IsNullOrWhiteSpace(current) && Guid.TryParse(current, out _))
            {
                return current;
            }
        }

        using var key = Registry.LocalMachine.CreateSubKey(RegistryPath, writable: true);

        var newGuid = Guid.NewGuid().ToString();
        key?.SetValue(GuidValueName, newGuid, RegistryValueKind.String);
        return newGuid;
    }

    public static string GetMachineName() => Environment.MachineName;
}
