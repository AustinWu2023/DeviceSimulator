using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace DeviceSimulator.Persistence;

/// <summary>加密與解密 MQTT 密碼，金鑰存在 <see cref="StorageOptions.KeysDirectory"/></summary>
public sealed class PasswordProtector(IDataProtectionProvider provider, ILogger<PasswordProtector> logger)
{
    private readonly IDataProtector _protector = provider.CreateProtector("MqttBroker.Password");

    public string Protect(string password) => _protector.Protect(password);

    /// <summary>金鑰遺失而無法解密時回傳 null，使用者重新輸入密碼即可，不影響啟動</summary>
    public string? Unprotect(string? encrypted)
    {
        if (string.IsNullOrEmpty(encrypted)) return null;
        try
        {
            return _protector.Unprotect(encrypted);
        }
        catch (CryptographicException ex)
        {
            logger.LogError(ex, "[Database] MQTT 密碼無法解密，請確認金鑰資料夾是否遺失，或到 MQTT Broker 頁重新輸入密碼");
            return null;
        }
    }
}
