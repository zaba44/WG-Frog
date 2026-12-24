// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FrogVXLAN.Security;

/// <summary>What can be protected with a PIN or password.</summary>
public enum ProtectedAction { Window, Keys, Changes, Connecting, Disconnecting }

/// <summary>A tunnel's own rule for connecting and disconnecting.</summary>
public enum ProtectionOverride { AsInSettings, AlwaysAsk, NeverAsk }

public enum PinResult { Correct, Wrong, Exhausted, NotSaved }

/// <summary>The rules, the PIN and the attempt counter. In the file they are encrypted with the vault key, so replacing them in Notepad achieves nothing.</summary>
public sealed class SecurityRules
{
    [JsonPropertyName("Chronione")] public bool[] Protected { get; set; } = new bool[5];
    [JsonPropertyName("BlokujPoMinutach")] public int LockAfterMinutes { get; set; } = 5;
    [JsonPropertyName("BlokujPoSchowaniu")] public bool LockWhenHidden { get; set; } = true;
    [JsonPropertyName("BlokujZWindows")] public bool LockOnSessionLock { get; set; } = true;
    [JsonPropertyName("Wyjatki")] public Dictionary<Guid, ProtectionOverride> Overrides { get; set; } = [];
    [JsonPropertyName("PinSol")] public byte[] PinSalt { get; set; } = [];
    [JsonPropertyName("PinSkrot")] public byte[] PinHash { get; set; } = [];
    [JsonPropertyName("ZleProby")] public int FailedAttempts { get; set; }

    [JsonIgnore] public bool HasPin => PinHash.Length > 0;
    public bool Protects(ProtectedAction c) => Protected[(int)c];
    public ProtectionOverride OverrideFor(Guid tunnel) => Overrides.GetValueOrDefault(tunnel);
    [JsonIgnore] public bool AnythingProtected => Protected.Any(x => x) || Overrides.ContainsValue(ProtectionOverride.AlwaysAsk);
}

/// <summary>There is a vault, but nobody has entered the password yet.</summary>
public sealed class VaultLockedException() : CryptographicException(T("Najpierw podaj hasło główne.", "Enter the master password first."));

/// <summary>AES-GCM: a random nonce (12 B), the tag (16 B), the content. The tag also covers the label, so data cannot be moved to another place in the file.</summary>
internal static class Cipher
{
    public const int KeyLength = 32, SaltLength = 16, Iterations = 600_000, MaxIterations = 10_000_000;
    private const int NonceLength = 12, TagLength = 16;

    public static byte[] Encrypt(byte[] key, byte[] content, string description)
    {
        var w = new byte[NonceLength + TagLength + content.Length];
        RandomNumberGenerator.Fill(w.AsSpan(0, NonceLength));
        using var a = new AesGcm(key, TagLength);
        a.Encrypt(w.AsSpan(0, NonceLength), content, w.AsSpan(NonceLength + TagLength), w.AsSpan(NonceLength, TagLength), Encoding.UTF8.GetBytes(description));
        return w;
    }

    /// <summary>A wrong key or changed data gives a CryptographicException.</summary>
    public static byte[] Decrypt(byte[] key, byte[] data, string description)
    {
        if (data.Length < NonceLength + TagLength) throw new CryptographicException(T("Dane są uszkodzone.", "The data is damaged."));
        var content = new byte[data.Length - NonceLength - TagLength];
        using var a = new AesGcm(key, TagLength);
        a.Decrypt(data.AsSpan(0, NonceLength), data.AsSpan(NonceLength + TagLength), data.AsSpan(NonceLength, TagLength), content, Encoding.UTF8.GetBytes(description));
        return content;
    }

    /// <summary>The same text typed on another computer may have its Polish letters composed differently, hence FormC.</summary>
    public static byte[] KeyFromPassword(string password, byte[] salt, int iterations)
    {
        if (iterations is < 1 or > MaxIterations) throw new CryptographicException(T("Dane są uszkodzone.", "The data is damaged."));
        return Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC)), salt, iterations, HashAlgorithmName.SHA256, KeyLength);
    }
}

/// <summary>
/// A random key encrypts the tunnels and the rules. The key itself is in the file in two envelopes: under the master password (which moves the tunnels to
/// another computer) and under the Windows account (so that nothing is asked every day). Without the second one the password is needed after every start.
/// </summary>
public sealed class Vault
{
    private const string KeyLabel = "wg-frog/klucz/1", RulesLabel = "wg-frog/zasady/1", Marker = "2:";
    private const int PinIterations = 100_000;
    private static readonly byte[] Entropy = "WG-Frog sejf"u8.ToArray();

    [JsonPropertyName("sol")] public byte[] Salt { get; set => field = value ?? []; } = [];
    [JsonPropertyName("iteracje")] public int Iterations { get; set; }
    [JsonPropertyName("podHaslem")] public byte[] KeyUnderPassword { get; set => field = value ?? []; } = [];
    /// <summary>Null is skipped on saving, because a null array would be saved as empty, which looks like an envelope from another computer.</summary>
    [JsonPropertyName("podKontem"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public byte[]? KeyUnderAccount { get; set; }
    [JsonPropertyName("zasady")] public byte[] EncryptedRules { get; set => field = value ?? []; } = [];

    private byte[]? _key;

    [JsonIgnore] public bool IsOpen => _key != null;

    /// <summary>The file was brought from another computer or Windows account.</summary>
    [JsonIgnore] public bool IsForeign { get; private set; }
    [JsonIgnore] public bool AsksPasswordAtStart => KeyUnderAccount == null;
    [JsonIgnore] public SecurityRules Rules { get; private set; } = new() { Protected = [true, true, true, true, true] };   // until the vault opens we do not know what is allowed

    // For tests: "another computer" is an account that cannot open the envelope.
    internal static Func<byte[], byte[]> ProtectWithAccount = k => ProtectedData.Protect(k, Entropy, DataProtectionScope.CurrentUser);
    internal static Func<byte[], byte[]> OpenAccountEnvelope = k => ProtectedData.Unprotect(k, Entropy, DataProtectionScope.CurrentUser);

    public static Vault CreateNew(string password, SecurityRules rules, bool passwordAtStart, int iterations = Cipher.Iterations)
    {
        var s = new Vault { _key = RandomNumberGenerator.GetBytes(Cipher.KeyLength), Salt = RandomNumberGenerator.GetBytes(Cipher.SaltLength), Iterations = iterations, Rules = rules };
        s.KeyUnderPassword = Cipher.Encrypt(Cipher.KeyFromPassword(password, s.Salt, iterations), s._key, KeyLabel);
        s.SetPasswordAtStart(passwordAtStart);
        s.StoreRules();
        return s;
    }

    public void SetPasswordAtStart(bool require) => KeyUnderAccount = require ? null : ProtectWithAccount(_key ?? throw new VaultLockedException());

    /// <summary>After loading the file: no questions, if it is the same Windows account.</summary>
    public void OpenWithAccount()
    {
        if (KeyUnderAccount == null) return;
        try { Accept(OpenAccountEnvelope(KeyUnderAccount)); }
        catch (CryptographicException) { IsForeign = true; }
    }

    /// <summary>Checks the password and opens the vault if it is closed. On another computer it creates a new account envelope; the file must be saved afterwards.</summary>
    public bool OpenWithPassword(string password)
    {
        byte[] k;
        try { k = Cipher.Decrypt(Cipher.KeyFromPassword(password, Salt, Iterations), KeyUnderPassword, KeyLabel); }
        catch (CryptographicException) { return false; }
        // An envelope replaced in the file opens with its own password but hides a different key. It must not unlock an open vault.
        if (_key != null && !CryptographicOperations.FixedTimeEquals(k, _key)) return false;
        if (_key == null) Accept(k);
        if (IsForeign)
        {
            KeyUnderAccount = ProtectWithAccount(k);
            IsForeign = false;
        }
        if (Rules.FailedAttempts > 0)
        {
            Rules.FailedAttempts = 0;
            StoreRules();
        }
        return true;
    }

    private void Accept(byte[] key)
    {
        SecurityRules z;
        try { z = JsonSerializer.Deserialize(Cipher.Decrypt(key, EncryptedRules, RulesLabel), Json.Default.SecurityRules)!; }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            z = Rules;   // someone changed the rules in the file: everything stays protected and the PIN does not work
        }
        (_key, Rules) = (key, z);
    }

    /// <summary>After every change of the rules. TunnelStore saves the file.</summary>
    public void StoreRules() => EncryptedRules = Cipher.Encrypt(_key ?? throw new VaultLockedException(), JsonSerializer.SerializeToUtf8Bytes(Rules, Json.Default.SecurityRules), RulesLabel);

    public string Encrypt(string text, Guid tunnel) =>
        Marker + Convert.ToBase64String(Cipher.Encrypt(_key ?? throw new VaultLockedException(), Encoding.UTF8.GetBytes(text), "wg-frog/tunel/" + tunnel));

    public string Decrypt(string data, Guid tunnel) =>
        Encoding.UTF8.GetString(Cipher.Decrypt(_key ?? throw new VaultLockedException(), Convert.FromBase64String(data[Marker.Length..]), "wg-frog/tunel/" + tunnel));

    public static bool IsVaultData(string data) => data.StartsWith(Marker, StringComparison.Ordinal);

    // The PIN is not a key, only a quick unlock of a program that already has the key.

    public const int MaxAttempts = 5;
    [JsonPropertyName("PinDziala")] public bool PinWorks => IsOpen && Rules.HasPin && Rules.FailedAttempts < MaxAttempts;
    [JsonPropertyName("ZostaloProb")] public int AttemptsLeft => Math.Max(0, MaxAttempts - Rules.FailedAttempts);

    public static string? ValidateNewPin(string pin) => pin.Length is < 4 or > 8 || !pin.All(char.IsAsciiDigit) ? T("PIN musi mieć od 4 do 8 cyfr.", "The PIN must have 4 to 8 digits.") : null;
    public static string? ValidateNewPassword(string password) => password.Length < 8 ? T("Hasło musi mieć co najmniej 8 znaków.", "The password must have at least 8 characters.") : null;

    /// <param name="pin">Null = remove the PIN.</param>
    public void SetPin(string? pin)
    {
        Rules.PinSalt = pin == null ? [] : RandomNumberGenerator.GetBytes(Cipher.SaltLength);
        Rules.PinHash = pin == null ? [] : Cipher.KeyFromPassword(pin, Rules.PinSalt, PinIterations);
        Rules.FailedAttempts = 0;
        StoreRules();
    }

    /// <param name="save">Saves the file. The attempt is counted before the check, so that killing the program does not undo it.
    /// False = saving failed, so there is no counter and the PIN is not checked.</param>
    public PinResult CheckPin(string pin, Func<bool> save)
    {
        if (!PinWorks) return PinResult.Exhausted;
        Rules.FailedAttempts++;
        StoreRules();
        if (!save())
        {
            Rules.FailedAttempts--;
            StoreRules();
            return PinResult.NotSaved;
        }
        if (!CryptographicOperations.FixedTimeEquals(Cipher.KeyFromPassword(pin, Rules.PinSalt, PinIterations), Rules.PinHash))
            return Rules.FailedAttempts >= MaxAttempts ? PinResult.Exhausted : PinResult.Wrong;
        Rules.FailedAttempts = 0;
        StoreRules();
        save();
        return PinResult.Correct;
    }
}
