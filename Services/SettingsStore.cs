using System.Runtime.InteropServices;
using System.Text.Json;
using UsenetDownloader.Models;
using Windows.Security.Credentials;

namespace UsenetDownloader.Services;

public sealed class SettingsStore : ISettingsStore
{
    private const string CredentialResource = "UsenetDownloader";
    private const string ArchivePasswordsResource = "UsenetDownloader.ArchivePasswords";
    private const string ArchivePasswordsUsername = "archive-passwords";
    private static readonly int CredentialNotFound = unchecked((int)0x80070490);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    private readonly string _settingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UsenetDownloader",
        "settings.json");

    public async Task<(ServerSettings Settings, string Password, string ArchivePasswords)> LoadAsync(
        CancellationToken cancellationToken = default)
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

        var password = string.IsNullOrEmpty(settings.Username)
            ? ""
            : ReadCredential(CredentialResource, settings.Username);
        var archivePasswords = ReadCredential(ArchivePasswordsResource, ArchivePasswordsUsername);
        return (settings, password, archivePasswords);
    }

    public async Task SaveAsync(
        ServerSettings settings,
        string password,
        string archivePasswords,
        CancellationToken cancellationToken = default)
    {
        await _saveGate.WaitAsync(cancellationToken);
        try
        {
            var directory = Path.GetDirectoryName(_settingsPath)
                ?? throw new InvalidOperationException("Could not determine the settings directory.");
            Directory.CreateDirectory(directory);
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            await File.WriteAllTextAsync(_settingsPath, json, cancellationToken);

            var vault = new PasswordVault();
            RemoveCredentials(vault, CredentialResource);
            if (!string.IsNullOrEmpty(settings.Username) && !string.IsNullOrEmpty(password))
            {
                vault.Add(new PasswordCredential(CredentialResource, settings.Username, password));
            }

            RemoveCredentials(vault, ArchivePasswordsResource);
            if (!string.IsNullOrEmpty(archivePasswords))
            {
                vault.Add(new PasswordCredential(
                    ArchivePasswordsResource,
                    ArchivePasswordsUsername,
                    archivePasswords));
            }
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private static string ReadCredential(string resource, string username)
    {
        try
        {
            var credential = new PasswordVault().Retrieve(resource, username);
            credential.RetrievePassword();
            return credential.Password;
        }
        catch (COMException exception) when (exception.HResult == CredentialNotFound)
        {
            return "";
        }
    }

    private static void RemoveCredentials(PasswordVault vault, string resource)
    {
        try
        {
            foreach (var credential in vault.FindAllByResource(resource))
            {
                vault.Remove(credential);
            }
        }
        catch (COMException exception) when (exception.HResult == CredentialNotFound)
        {
        }
    }
}
