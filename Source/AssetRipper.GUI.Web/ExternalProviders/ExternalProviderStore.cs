using System.Text.Json;
using AssetRipper.Import.Logging;
using AssetRipper.IO.Files;

namespace AssetRipper.GUI.Web.ExternalProviders;

/// <summary>
/// Thread-safe persistent allowlist of user-configured external FileSystem providers.
/// AssetRipper only executes scripts explicitly registered here; it never auto-runs scripts from game directories.
/// </summary>
public static class ExternalProviderStore
{
	public const string EnvConfigPath = "ASSETRIPPER_EXTERNAL_PROVIDERS";
	public const string DefaultConfigFileName = "external_providers.json";

	private static readonly Lock SyncLock = new();

	public static string ConfigPath
	{
		get
		{
			string? envPath = Environment.GetEnvironmentVariable(EnvConfigPath);
			if (!string.IsNullOrWhiteSpace(envPath))
			{
				return Path.GetFullPath(envPath);
			}
			return Path.Join(LocalFileSystem.ExecutingDirectory, DefaultConfigFileName);
		}
	}

	public static List<ExternalProviderEntry> GetAll()
	{
		lock (SyncLock)
		{
			return LoadUnlocked().Providers;
		}
	}

	public static ExternalProviderEntry? GetById(string id)
	{
		lock (SyncLock)
		{
			return LoadUnlocked().Providers.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));
		}
	}

	public static ExternalProviderEntry Add(
		string name,
		string command,
		IReadOnlyList<string> args,
		string? workingDirectory,
		int timeoutSeconds)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentException.ThrowIfNullOrWhiteSpace(command);

		lock (SyncLock)
		{
			ExternalProviderConfigFile config = LoadUnlocked();
			ExternalProviderEntry entry = new()
			{
				Id = Guid.NewGuid().ToString("N")[..12],
				Name = name.Trim(),
				Enabled = true,
				Command = command.Trim(),
				Args = args.ToList(),
				WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? null : workingDirectory.Trim(),
				TimeoutSeconds = System.Math.Clamp(timeoutSeconds, 1, 600),
			};
			config.Providers.Add(entry);
			SaveUnlocked(config);
			return entry;
		}
	}

	public static bool SetEnabled(string id, bool enabled)
	{
		lock (SyncLock)
		{
			ExternalProviderConfigFile config = LoadUnlocked();
			ExternalProviderEntry? entry = config.Providers.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));
			if (entry is null)
			{
				return false;
			}
			entry.Enabled = enabled;
			SaveUnlocked(config);
			return true;
		}
	}

	public static bool Remove(string id)
	{
		lock (SyncLock)
		{
			ExternalProviderConfigFile config = LoadUnlocked();
			int removed = config.Providers.RemoveAll(p => string.Equals(p.Id, id, StringComparison.Ordinal));
			if (removed == 0)
			{
				return false;
			}
			SaveUnlocked(config);
			return true;
		}
	}

	private static ExternalProviderConfigFile LoadUnlocked()
	{
		string path = ConfigPath;
		if (!File.Exists(path))
		{
			return new ExternalProviderConfigFile();
		}

		try
		{
			string json = File.ReadAllText(path);
			ExternalProviderConfigFile? parsed = JsonSerializer.Deserialize(json, ExternalProviderJsonContext.Default.ExternalProviderConfigFile);
			if (parsed is null)
			{
				return new ExternalProviderConfigFile();
			}
			parsed.Providers ??= [];
			foreach (ExternalProviderEntry entry in parsed.Providers)
			{
				if (string.IsNullOrWhiteSpace(entry.Id))
				{
					entry.Id = Guid.NewGuid().ToString("N")[..12];
				}
				entry.Args ??= [];
				entry.TimeoutSeconds = System.Math.Clamp(entry.TimeoutSeconds <= 0 ? 120 : entry.TimeoutSeconds, 1, 600);
			}
			return parsed;
		}
		catch (Exception ex)
		{
			Logger.Warning(LogCategory.Import, $"ExternalProviders: failed to parse '{path}': {ex.Message}");
			return new ExternalProviderConfigFile();
		}
	}

	private static void SaveUnlocked(ExternalProviderConfigFile config)
	{
		string path = ConfigPath;
		string? dir = Path.GetDirectoryName(path);
		if (!string.IsNullOrEmpty(dir))
		{
			Directory.CreateDirectory(dir);
		}
		string json = JsonSerializer.Serialize(config, ExternalProviderJsonContext.Default.ExternalProviderConfigFile);
		string tmpPath = $"{path}.{Environment.ProcessId}.tmp";
		try
		{
			File.WriteAllText(tmpPath, json);
			File.Move(tmpPath, path, overwrite: true);
		}
		finally
		{
			if (File.Exists(tmpPath))
			{
				try
				{
					File.Delete(tmpPath);
				}
				catch
				{
				}
			}
		}
	}
}
