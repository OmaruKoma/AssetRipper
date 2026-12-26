using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AssetRipper.Import.Logging;
using AssetRipper.IO.Files;
using AssetRipper.IO.Files.Transforms;

namespace AssetRipper.GUI.Web.ExternalProviders;

/// <summary>
/// Executes user-registered External FileSystem Providers (Protocol v1) over stdin/stdout JSON
/// and composes their returned rules into a <see cref="TransformFileSystem"/>.
/// </summary>
public static class ExternalProviderRunner
{
	private sealed record ProviderRunOutcome(
		bool Success,
		int? ExitCode,
		long ElapsedMs,
		ExternalProviderResponse? Response,
		string Stderr,
		string? Error);

	public static FileSystem ResolveFileSystem(IReadOnlyList<string> paths)
	{
		if (paths.Count == 0)
		{
			return LocalFileSystem.Instance;
		}

		List<ExternalProviderEntry> enabledProviders = ExternalProviderStore.GetAll()
			.Where(p => p.Enabled && !string.IsNullOrWhiteSpace(p.Command))
			.ToList();
		if (enabledProviders.Count == 0)
		{
			return LocalFileSystem.Instance;
		}

		StringComparer comparer = OperatingSystem.IsWindows()
			? StringComparer.OrdinalIgnoreCase
			: StringComparer.Ordinal;
		Dictionary<string, FileTransform> transforms = new(comparer);

		foreach (ExternalProviderEntry provider in enabledProviders)
		{
			ProviderRunOutcome outcome = RunProvider(provider, paths);
			LogStderr(provider.Name, outcome.Stderr);

			if (!outcome.Success)
			{
				Logger.Warning(LogCategory.Import, $"ExternalProvider '{provider.Name}' failed ({outcome.ElapsedMs}ms): {outcome.Error}");
				continue;
			}

			ExternalProviderResponse? response = outcome.Response;
			if (response is null || !response.Matched)
			{
				continue;
			}

			if (!string.IsNullOrWhiteSpace(response.Message))
			{
				Logger.Info(LogCategory.Import, $"ExternalProvider '{provider.Name}': {response.Message}");
			}

			if (response.Files is null || response.Files.Count == 0)
			{
				Logger.Info(LogCategory.Import, $"ExternalProvider '{provider.Name}' matched but returned no file transforms.");
				continue;
			}

			int added = 0;
			int skipped = 0;
			foreach (ExternalProviderFileRule rule in response.Files)
			{
				if (!TryBuildTransform(rule, out string? fullPath, out FileTransform? transform, out string? reason))
				{
					skipped++;
					Logger.Warning(LogCategory.Import, $"ExternalProvider '{provider.Name}': skipped rule for '{rule.Path}': {reason}");
					continue;
				}
				// First-match-wins per normalized file path.
				if (transforms.TryAdd(fullPath, transform))
				{
					added++;
				}
			}

			Logger.Info(LogCategory.Import, $"ExternalProvider '{provider.Name}' registered {added} file transform(s) in {outcome.ElapsedMs}ms (skipped {skipped}).");
		}

		if (transforms.Count == 0)
		{
			return LocalFileSystem.Instance;
		}

		Logger.Info(LogCategory.Import, $"ExternalProviders: streaming transform layer active for {transforms.Count} file(s).");
		return new TransformFileSystem(transforms);
	}

	public static ExternalProviderTestResult TestProvider(string providerId, string samplePath)
	{
		ExternalProviderEntry? provider = ExternalProviderStore.GetById(providerId);
		if (provider is null)
		{
			return new ExternalProviderTestResult
			{
				ProviderId = providerId,
				SamplePath = samplePath,
				Success = false,
				Error = "Provider not found.",
			};
		}

		ProviderRunOutcome outcome = RunProvider(provider, [samplePath]);
		Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);
		int valid = 0;
		int skipped = 0;

		if (outcome.Success && outcome.Response is { Matched: true, Files: { } files })
		{
			foreach (ExternalProviderFileRule rule in files)
			{
				if (TryBuildTransform(rule, out _, out _, out _))
				{
					valid++;
					string key = rule.Transform.Trim().ToLowerInvariant();
					counts[key] = counts.TryGetValue(key, out int cur) ? cur + 1 : 1;
				}
				else
				{
					skipped++;
				}
			}
		}

		return new ExternalProviderTestResult
		{
			ProviderId = provider.Id,
			ProviderName = provider.Name,
			SamplePath = samplePath,
			Success = outcome.Success,
			Matched = outcome.Response?.Matched ?? false,
			ReportedProvider = outcome.Response?.Provider,
			Message = outcome.Response?.Message,
			ExitCode = outcome.ExitCode,
			ElapsedMs = outcome.ElapsedMs,
			ValidRuleCount = valid,
			SkippedRuleCount = skipped,
			TransformCounts = counts,
			Stderr = Truncate(outcome.Stderr, 2000),
			Error = outcome.Error,
		};
	}

	private static ProviderRunOutcome RunProvider(ExternalProviderEntry provider, IReadOnlyList<string> paths)
	{
		Stopwatch sw = Stopwatch.StartNew();
		int timeoutMs = System.Math.Clamp(provider.TimeoutSeconds, 1, 600) * 1000;

		ProcessStartInfo psi = new()
		{
			FileName = provider.Command,
			UseShellExecute = false,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			CreateNoWindow = true,
			StandardOutputEncoding = Encoding.UTF8,
			StandardErrorEncoding = Encoding.UTF8,
		};
		foreach (string arg in provider.Args)
		{
			psi.ArgumentList.Add(arg);
		}
		if (!string.IsNullOrWhiteSpace(provider.WorkingDirectory) && Directory.Exists(provider.WorkingDirectory))
		{
			psi.WorkingDirectory = provider.WorkingDirectory;
		}

		try
		{
			using Process? process = Process.Start(psi);
			if (process is null)
			{
				return new ProviderRunOutcome(false, null, sw.ElapsedMilliseconds, null, "", $"Failed to start '{provider.Command}'.");
			}

			string requestJson = JsonSerializer.Serialize(
				new ExternalProviderRequest { ProtocolVersion = 1, Paths = paths },
				ExternalProviderJsonContext.Default.ExternalProviderRequest);

			Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
			Task<string> stderrTask = process.StandardError.ReadToEndAsync();

			try
			{
				process.StandardInput.Write(requestJson);
				process.StandardInput.Close();
			}
			catch
			{
				// Process may have exited before reading stdin.
			}

			if (!process.WaitForExit(timeoutMs))
			{
				try
				{
					process.Kill(entireProcessTree: true);
				}
				catch
				{
				}
				return new ProviderRunOutcome(false, null, sw.ElapsedMilliseconds, null, "", $"Timed out after {timeoutMs / 1000}s.");
			}

			string stdout = stdoutTask.GetAwaiter().GetResult().Trim();
			string stderr = stderrTask.GetAwaiter().GetResult().Trim();

			if (process.ExitCode != 0)
			{
				return new ProviderRunOutcome(false, process.ExitCode, sw.ElapsedMilliseconds, null, stderr, $"Exited with code {process.ExitCode}.");
			}

			if (string.IsNullOrEmpty(stdout))
			{
				return new ProviderRunOutcome(false, process.ExitCode, sw.ElapsedMilliseconds, null, stderr, "Provider returned empty stdout (expected JSON).");
			}

			ExternalProviderResponse? response = JsonSerializer.Deserialize(stdout, ExternalProviderJsonContext.Default.ExternalProviderResponse);
			if (response is null)
			{
				return new ProviderRunOutcome(false, process.ExitCode, sw.ElapsedMilliseconds, null, stderr, "Failed to deserialize provider JSON response.");
			}

			return new ProviderRunOutcome(true, process.ExitCode, sw.ElapsedMilliseconds, response, stderr, null);
		}
		catch (Exception ex)
		{
			return new ProviderRunOutcome(false, null, sw.ElapsedMilliseconds, null, "", ex.Message);
		}
	}

	private static bool TryBuildTransform(
		ExternalProviderFileRule rule,
		[NotNullWhen(true)] out string? fullPath,
		[NotNullWhen(true)] out FileTransform? transform,
		[NotNullWhen(false)] out string? error)
	{
		fullPath = null;
		transform = null;

		if (string.IsNullOrWhiteSpace(rule.Path))
		{
			error = "Missing 'path'.";
			return false;
		}
		if (string.IsNullOrWhiteSpace(rule.Transform))
		{
			error = "Missing 'transform'.";
			return false;
		}

		try
		{
			fullPath = Path.GetFullPath(rule.Path);
		}
		catch (Exception ex)
		{
			error = $"Invalid path: {ex.Message}";
			return false;
		}

		string kind = rule.Transform.Trim().ToLowerInvariant();
		switch (kind)
		{
			case "strip_prefix":
				if (rule.Offset is not >= 0)
				{
					error = "'strip_prefix' requires non-negative 'offset'.";
					return false;
				}
				transform = new StripPrefixTransform(rule.Offset.Value);
				error = null;
				return true;

			case "xor":
				if (!TryDecodeHex(rule.KeyHex, out byte[]? xorKey) || xorKey.Length == 0)
				{
					error = "'xor' requires non-empty hex 'keyHex'.";
					return false;
				}
				if (rule.MaxBytes is < 0)
				{
					error = "'maxBytes' must be non-negative.";
					return false;
				}
				transform = new XorTransform(xorKey, rule.MaxBytes);
				error = null;
				return true;

			case "aes_ctr":
				if (!TryDecodeHex(rule.KeyHex, out byte[]? ctrKey) || ctrKey.Length is not (16 or 24 or 32))
				{
					error = "'aes_ctr' requires 16/24/32-byte hex 'keyHex'.";
					return false;
				}
				if (!TryDecodeHex(rule.IvHex, out byte[]? iv) || iv.Length != 16)
				{
					error = "'aes_ctr' requires 16-byte hex 'ivHex'.";
					return false;
				}
				AesCtrMode mode = string.Equals(rule.CounterEndian, "little", StringComparison.OrdinalIgnoreCase)
					? AesCtrMode.StandardLittleEndian
					: AesCtrMode.StandardBigEndian;
				transform = new AesCtrTransform(ctrKey, iv, mode);
				error = null;
				return true;

			case "aes_ctr_seekable":
				byte[]? seekableKey;
				if (!string.IsNullOrWhiteSpace(rule.KeyHex))
				{
					if (!TryDecodeHex(rule.KeyHex, out seekableKey) || seekableKey.Length is not (16 or 24 or 32))
					{
						error = "'aes_ctr_seekable' 'keyHex' must be 16/24/32 bytes.";
						return false;
					}
				}
				else if (!string.IsNullOrEmpty(rule.Password) && !string.IsNullOrEmpty(rule.Salt))
				{
					int iterations = rule.Iterations is > 0 ? rule.Iterations.Value : 1000;
					seekableKey = AesCtrStream.DerivePbkdf2Sha1Key(rule.Password, rule.Salt, iterations);
				}
				else
				{
					error = "'aes_ctr_seekable' requires either 'keyHex' or ('password' + 'salt').";
					return false;
				}
				transform = new AesCtrSeekableTransform(seekableKey);
				error = null;
				return true;

			case "redirect":
				if (string.IsNullOrWhiteSpace(rule.TargetPath))
				{
					error = "'redirect' requires 'targetPath'.";
					return false;
				}
				try
				{
					string targetFull = Path.GetFullPath(rule.TargetPath);
					transform = new RedirectTransform(targetFull);
					error = null;
					return true;
				}
				catch (Exception ex)
				{
					error = $"Invalid targetPath: {ex.Message}";
					return false;
				}

			default:
				error = $"Unsupported transform '{rule.Transform}'.";
				return false;
		}
	}

	private static bool TryDecodeHex(string? hex, [NotNullWhen(true)] out byte[]? bytes)
	{
		bytes = null;
		if (string.IsNullOrWhiteSpace(hex))
		{
			return false;
		}
		try
		{
			bytes = Convert.FromHexString(hex.Trim());
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static void LogStderr(string providerName, string stderr)
	{
		if (string.IsNullOrWhiteSpace(stderr))
		{
			return;
		}
		foreach (string line in stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			Logger.Info(LogCategory.Import, $"ExternalProvider [{providerName}]: {line}");
		}
	}

	private static string? Truncate(string? value, int maxLength)
	{
		if (string.IsNullOrEmpty(value))
		{
			return null;
		}
		return value.Length <= maxLength ? value : value[..maxLength] + "\n…(truncated)";
	}
}
