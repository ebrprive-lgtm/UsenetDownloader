using System.Runtime.InteropServices;
using System.Text.Json;
using UsenetDownloader.Models;
using Windows.Security.Credentials;

namespace UsenetDownloader.Services;

public sealed class SettingsStore
{
    private const string CredentialResource = "UsenetDownloader";
    private static readonly int CredentialNotFound = unchecked((int)0x80070490);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _settingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UsenetDownloader",
        "settings.json");

    public async Task<(ServerSettings Settings, string Password)> LoadAsync(CancellationToken cancellationToken = default)
    {
        ServerSettings settings;
        if (File.Exists(_settingsPath))
        {
            var json = await File.ReadAllTextAsync(_settingsPath, cancellationToken);
            settings = JsonSerializer.Deserialize<ServerSettings>(json)
                ?? throw new InvalidDataException("The saved settings file is empty or invalid.");
        }
        else
        {
            settings = new ServerSettings();
        }

        var password = string.IsNullOrEmpty(settings.Username) ? "" : ReadPassword(settings.Username);
        return (settings, password);
    }

    public async Task SaveAsync(ServerSettings settings, string password, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(_settingsPath)
            ?? throw new InvalidOperationException("Could not determine the settings directory.");
        Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        await File.WriteAllTextAsync(_settingsPath, json, cancellationToken);

        var vault = new PasswordVault();
        RemoveCredentials(vault);
        if (!string.IsNullOrEmpty(settings.Username) && !string.IsNullOrEmpty(password))
        {
            vault.Add(new PasswordCredential(CredentialResource, settings.Username, password));
        }
    }

    private static string ReadPassword(string username)
    {
        try
        {
            var credential = new PasswordVault().Retrieve(CredentialResource, username);
            credential.RetrievePassword();
            return credential.Password;
        }
        catch (COMException exception) when (exception.HResult == CredentialNotFound)
        {
            return "";
        }
    }

    private static void RemoveCredentials(PasswordVault vault)
    {
        try
        {
            foreach (var credential in vault.FindAllByResource(CredentialResource))
            {
                vault.Remove(credential);
            }
        }
        catch (COMException exception) when (exception.HResult == CredentialNotFound)
        {
        }
    }
}
