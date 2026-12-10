using Microsoft.Win32;

namespace Switcher.Core;

/// <summary>The part of HKCU the router needs; keys are relative to HKCU, the default value is named "". Replaced by tests.</summary>
public interface IUserRegistry
{
    bool KeyExists(string key);
    string? GetValue(string key, string name);
    /// <summary>The key has a subkey or a value.</summary>
    bool HasContent(string key);
    /// <summary>Creates the key when it is missing; what else is in it stays.</summary>
    void SetValue(string key, string name, string value);
    void DeleteValue(string key, string name);
    /// <summary>With everything under it; nothing happens when it is not there.</summary>
    void DeleteKey(string key);
}

public sealed class UserRegistry : IUserRegistry
{
    public bool KeyExists(string key)
    {
        using var found = Registry.CurrentUser.OpenSubKey(key);
        return found is not null;
    }

    public string? GetValue(string key, string name)
    {
        using var found = Registry.CurrentUser.OpenSubKey(key);
        return found?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString();
    }

    public bool HasContent(string key)
    {
        using var found = Registry.CurrentUser.OpenSubKey(key);
        return found is not null && (found.SubKeyCount > 0 || found.ValueCount > 0);
    }

    public void SetValue(string key, string name, string value)
    {
        using var made = Registry.CurrentUser.CreateSubKey(key);
        made.SetValue(name, value, RegistryValueKind.String);
    }

    public void DeleteValue(string key, string name)
    {
        using var found = Registry.CurrentUser.OpenSubKey(key, writable: true);
        found?.DeleteValue(name, throwOnMissingValue: false);
    }

    public void DeleteKey(string key) => Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
}

/// <summary>Where the router is registered. <see cref="Windows"/> is the real place; tests give a throwaway one.</summary>
public sealed record RouterKeys(string Classes, string Capability, string AppList)
{
    public static RouterKeys Windows { get; } = new(@"Software\Classes", @"Software\ClaudeProfileSwitcher\Capabilities",
        @"Software\RegisteredApplications");

    public const string Scheme = "claude", ProgId = "ClaudeProfileRouter.claude", AppName = "ClaudeProfileRouter",
        DisplayName = "Claude Profile Router";

    public string SchemeKey => $@"{Classes}\{Scheme}";
    public string SchemeCommandKey => $@"{SchemeKey}\shell\open\command";
    public string ProgIdKey => $@"{Classes}\{ProgId}";
    public string ProgIdCommandKey => $@"{ProgIdKey}\shell\open\command";
}
