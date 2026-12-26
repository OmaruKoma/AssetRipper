using AssetRipper.GUI.Web.Paths;
using Microsoft.AspNetCore.Http;

namespace AssetRipper.GUI.Web.ExternalProviders;

public sealed class ExternalProvidersPage : DefaultPage
{
	public static ExternalProvidersPage Instance { get; } = new();

	private static ExternalProviderTestResult? LastTestResult { get; set; }

	public override string GetTitle() => "External Providers";

	public override void WriteInnerContent(TextWriter writer)
	{
		List<ExternalProviderEntry> providers = ExternalProviderStore.GetAll();
		int enabledCount = providers.Count(p => p.Enabled);

		new H1(writer).WithClass("text-center mb-3").Close("External FileSystem Providers");

		using (new Div(writer).WithClass("border rounded p-3 m-2").End())
		{
			using (new P(writer).WithClass("mb-1").End())
			{
				new Strong(writer).Close("Config file: ");
				new Code(writer).Close(ExternalProviderStore.ConfigPath);
			}
			new P(writer).WithClass("text-secondary mb-0").Close(
				$"Registered: {providers.Count} | Enabled: {enabledCount}. " +
				"Only providers explicitly listed here are executed (never scripts inside game folders).");
		}

		WriteTestResultBanner(writer);
		WriteProvidersTable(writer, providers);
		WriteTestProviderForm(writer, providers);
		WriteAddProviderForm(writer);
		WriteProtocolQuickReference(writer);
	}

	private static void WriteTestResultBanner(TextWriter writer)
	{
		ExternalProviderTestResult? result = LastTestResult;
		if (result is null)
		{
			return;
		}

		string alertClass = !result.Success
			? "alert alert-danger m-2"
			: (result.Matched ? "alert alert-success m-2" : "alert alert-secondary m-2");

		using (new Div(writer).WithClass(alertClass).End())
		{
			string status = !result.Success
				? "FAILED"
				: (result.Matched ? "MATCHED" : "NOT MATCHED");
			new H5(writer).WithClass("alert-heading mb-1").Close($"Test Result: {result.ProviderName} — {status} ({result.ElapsedMs}ms)");
			new P(writer).WithClass("mb-1").Close($"Path: {result.SamplePath}");
			if (!string.IsNullOrEmpty(result.Error))
			{
				new P(writer).WithClass("mb-1").Close($"Error: {result.Error}");
			}
			else
			{
				string breakdown = result.TransformCounts.Count == 0
					? "none"
					: string.Join(", ", result.TransformCounts.Select(kv => $"{kv.Key}={kv.Value}"));
				new P(writer).WithClass("mb-1").Close(
					$"Exit code: {result.ExitCode} | Valid rules: {result.ValidRuleCount} | Skipped: {result.SkippedRuleCount} | Transforms: {breakdown}");
				if (!string.IsNullOrEmpty(result.Message))
				{
					new P(writer).WithClass("mb-1").Close($"Message: {result.Message}");
				}
			}
			if (!string.IsNullOrEmpty(result.Stderr))
			{
				new Pre(writer).WithClass("bg-dark text-light rounded p-2 mb-0 mt-2").Close(result.Stderr);
			}
		}
	}

	private static void WriteProvidersTable(TextWriter writer, List<ExternalProviderEntry> providers)
	{
		using (new Div(writer).WithClass("border rounded p-3 m-2").End())
		{
			new H2(writer).Close("Registered Providers");
			if (providers.Count == 0)
			{
				new P(writer).WithClass("text-secondary mb-0").Close("No external providers registered yet. Add one below.");
				return;
			}

			using (new Table(writer).WithClass("table table-dark table-striped align-middle mb-0").End())
			{
				using (new Thead(writer).End())
				{
					using (new Tr(writer).End())
					{
						new Th(writer).Close("Name");
						new Th(writer).Close("Status");
						new Th(writer).Close("Command");
						new Th(writer).Close("Timeout");
						new Th(writer).Close("Actions");
					}
				}
				using (new Tbody(writer).End())
				{
					foreach (ExternalProviderEntry p in providers)
					{
						using (new Tr(writer).End())
						{
							new Td(writer).Close(p.Name);
							using (new Td(writer).End())
							{
								new Span(writer)
									.WithClass(p.Enabled ? "badge bg-success" : "badge bg-secondary")
									.Close(p.Enabled ? "Enabled" : "Disabled");
							}
							using (new Td(writer).End())
							{
								string cmdDisplay = p.Args.Count == 0
									? p.Command
									: $"{p.Command} {string.Join(" ", p.Args)}";
								new Code(writer).Close(cmdDisplay);
								if (!string.IsNullOrWhiteSpace(p.WorkingDirectory))
								{
									new Div(writer).WithClass("small text-secondary").Close($"cwd: {p.WorkingDirectory}");
								}
							}
							new Td(writer).Close($"{p.TimeoutSeconds}s");
							using (new Td(writer).End())
							{
								using (new Div(writer).WithClass("d-flex gap-1").End())
								{
									using (new Form(writer).WithAction("/ExternalProviders/Toggle").WithMethod("post").End())
									{
										new Input(writer).WithType("hidden").WithName("Id").WithValue(p.Id.ToHtml()).Close();
										new Input(writer).WithType("hidden").WithName("Enabled").WithValue((!p.Enabled).ToString().ToLowerInvariant()).Close();
										new Input(writer)
											.WithType("submit")
											.WithClass(p.Enabled ? "btn btn-sm btn-warning" : "btn btn-sm btn-success")
											.WithValue(p.Enabled ? "Disable" : "Enable")
											.Close();
									}
									using (new Form(writer).WithAction("/ExternalProviders/Remove").WithMethod("post").End())
									{
										new Input(writer).WithType("hidden").WithName("Id").WithValue(p.Id.ToHtml()).Close();
										new Input(writer).WithType("submit").WithClass("btn btn-sm btn-danger").WithValue("Remove").Close();
									}
								}
							}
						}
					}
				}
			}
		}
	}

	private static void WriteTestProviderForm(TextWriter writer, List<ExternalProviderEntry> providers)
	{
		if (providers.Count == 0)
		{
			return;
		}

		using (new Div(writer).WithClass("border rounded p-3 m-2").End())
		{
			new H2(writer).Close("Test Provider");
			using (new Form(writer).WithAction("/ExternalProviders/Test").WithMethod("post").End())
			{
				using (new Div(writer).WithClass("row g-2 align-items-end").End())
				{
					using (new Div(writer).WithClass("col-md-3").End())
					{
						new Label(writer).WithClass("form-label").WithFor("test-provider-id").Close("Provider");
						using (new Select(writer).WithClass("form-select").WithId("test-provider-id").WithName("Id").End())
						{
							foreach (ExternalProviderEntry p in providers)
							{
								new Option(writer).WithValue(p.Id.ToHtml()).Close(p.Name);
							}
						}
					}
					using (new Div(writer).WithClass("col-md-7").End())
					{
						new Label(writer).WithClass("form-label").WithFor("test-sample-path").Close("Game Folder or File Path");
						new Input(writer)
							.WithType("text")
							.WithClass("form-control")
							.WithId("test-sample-path")
							.WithName("SamplePath")
							.WithPlaceholder(@"D:\Games\MyUnityGame".ToHtml())
							.Close();
					}
					using (new Div(writer).WithClass("col-md-2").End())
					{
						new Input(writer).WithType("submit").WithClass("btn btn-primary w-100").WithValue("Run Test").Close();
					}
				}
			}
		}
	}

	private static void WriteAddProviderForm(TextWriter writer)
	{
		using (new Div(writer).WithClass("border rounded p-3 m-2").End())
		{
			new H2(writer).Close("Add External Provider");
			using (new Form(writer).WithAction("/ExternalProviders/Add").WithMethod("post").End())
			{
				using (new Div(writer).WithClass("row g-2 mb-2").End())
				{
					using (new Div(writer).WithClass("col-md-4").End())
					{
						new Label(writer).WithClass("form-label").WithFor("add-name").Close("Name");
						new Input(writer).WithType("text").WithClass("form-control").WithId("add-name").WithName("Name").WithPlaceholder("My Decryptor").Close();
					}
					using (new Div(writer).WithClass("col-md-5").End())
					{
						new Label(writer).WithClass("form-label").WithFor("add-command").Close("Command (executable)");
						new Input(writer).WithType("text").WithClass("form-control").WithId("add-command").WithName("Command").WithPlaceholder("node").Close();
					}
					using (new Div(writer).WithClass("col-md-3").End())
					{
						new Label(writer).WithClass("form-label").WithFor("add-timeout").Close("Timeout (seconds)");
						new Input(writer).WithType("number").WithClass("form-control").WithId("add-timeout").WithName("TimeoutSeconds").WithValue("120").Close();
					}
				}

				using (new Div(writer).WithClass("mb-2").End())
				{
					new Label(writer).WithClass("form-label").WithFor("add-args").Close("Arguments (one argument per line — preserves spaces)");
					new TextArea(writer)
						.WithClass("form-control font-monospace")
						.WithId("add-args")
						.WithName("Args")
						.WithRows("2")
						.WithPlaceholder(@"D:\tools\my-provider\provider.mjs".ToHtml())
						.Close();
				}

				using (new Div(writer).WithClass("mb-3").End())
				{
					new Label(writer).WithClass("form-label").WithFor("add-cwd").Close("Working Directory (optional)");
					new Input(writer).WithType("text").WithClass("form-control").WithId("add-cwd").WithName("WorkingDirectory").Close();
				}

				new Input(writer).WithType("submit").WithClass("btn btn-success").WithValue("Add Provider").Close();
			}
		}
	}

	private static void WriteProtocolQuickReference(TextWriter writer)
	{
		using (new Div(writer).WithClass("border rounded p-3 m-2").End())
		{
			new H3(writer).Close("Protocol v1 Quick Reference");
			new P(writer).WithClass("text-secondary mb-2").Close(
				"AssetRipper sends JSON on stdin: { \"protocolVersion\": 1, \"paths\": [\"...\"] } and reads JSON from stdout:");
			new Pre(writer).WithClass("bg-dark-subtle rounded p-2 mb-2").Close(
				"{\n  \"matched\": true,\n  \"provider\": \"example\",\n  \"files\": [\n    { \"path\": \"...\", \"transform\": \"strip_prefix\", \"offset\": 16 },\n    { \"path\": \"...\", \"transform\": \"xor\", \"keyHex\": \"deadbeef\", \"maxBytes\": 256 },\n    { \"path\": \"...\", \"transform\": \"aes_ctr\", \"keyHex\": \"...\", \"ivHex\": \"...\", \"counterEndian\": \"big\" },\n    { \"path\": \"...\", \"transform\": \"aes_ctr_seekable\", \"keyHex\": \"...\" },\n    { \"path\": \"...\", \"transform\": \"redirect\", \"targetPath\": \"...\" }\n  ]\n}");
			new P(writer).WithClass("small text-secondary mb-0").Close("Full specification and Python/Node.js templates: EXTERNAL_PROVIDERS.md");
		}
	}

	private static bool TryGetFormString(IFormCollection form, string key, [NotNullWhen(true)] out string? value)
	{
		if (form.TryGetValue(key, out Microsoft.Extensions.Primitives.StringValues values) && values.Count > 0)
		{
			value = values[0];
			return value is not null;
		}
		value = null;
		return false;
	}

	public static Task HandleAddPostRequest(HttpContext context)
	{
		IFormCollection form = context.Request.Form;
		if (!TryGetFormString(form, "Name", out string? name) || string.IsNullOrWhiteSpace(name)
			|| !TryGetFormString(form, "Command", out string? command) || string.IsNullOrWhiteSpace(command))
		{
			return Results.BadRequest("Name and Command are required.").ExecuteAsync(context);
		}

		List<string> args = [];
		if (TryGetFormString(form, "Args", out string? rawArgs) && !string.IsNullOrWhiteSpace(rawArgs))
		{
			foreach (string line in rawArgs.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
			{
				string trimmed = line.Trim();
				if (trimmed.Length > 0)
				{
					args.Add(trimmed);
				}
			}
		}

		TryGetFormString(form, "WorkingDirectory", out string? workingDir);
		int timeout = 120;
		if (TryGetFormString(form, "TimeoutSeconds", out string? timeoutStr) && int.TryParse(timeoutStr, out int parsedTimeout))
		{
			timeout = parsedTimeout;
		}

		ExternalProviderStore.Add(name, command, args, workingDir, timeout);
		return Results.Redirect("/ExternalProviders").ExecuteAsync(context);
	}

	public static Task HandleTogglePostRequest(HttpContext context)
	{
		IFormCollection form = context.Request.Form;
		if (!TryGetFormString(form, "Id", out string? id) || string.IsNullOrWhiteSpace(id))
		{
			return Results.BadRequest("Id is required.").ExecuteAsync(context);
		}

		bool enabled = TryGetFormString(form, "Enabled", out string? enabledStr) && bool.TryParse(enabledStr, out bool parsed) && parsed;
		ExternalProviderStore.SetEnabled(id, enabled);
		return Results.Redirect("/ExternalProviders").ExecuteAsync(context);
	}

	public static Task HandleRemovePostRequest(HttpContext context)
	{
		IFormCollection form = context.Request.Form;
		if (!TryGetFormString(form, "Id", out string? id) || string.IsNullOrWhiteSpace(id))
		{
			return Results.BadRequest("Id is required.").ExecuteAsync(context);
		}

		ExternalProviderStore.Remove(id);
		return Results.Redirect("/ExternalProviders").ExecuteAsync(context);
	}

	public static Task HandleTestPostRequest(HttpContext context)
	{
		IFormCollection form = context.Request.Form;
		if (!TryGetFormString(form, "Id", out string? id) || string.IsNullOrWhiteSpace(id)
			|| !TryGetFormString(form, "SamplePath", out string? samplePath) || string.IsNullOrWhiteSpace(samplePath))
		{
			return Results.BadRequest("Provider Id and SamplePath are required.").ExecuteAsync(context);
		}

		LastTestResult = ExternalProviderRunner.TestProvider(id, samplePath.Trim());
		return Results.Redirect("/ExternalProviders").ExecuteAsync(context);
	}
}
