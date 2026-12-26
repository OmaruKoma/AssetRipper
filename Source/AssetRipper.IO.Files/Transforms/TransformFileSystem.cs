using System.Text;

namespace AssetRipper.IO.Files.Transforms;

/// <summary>
/// A <see cref="FileSystem"/> wrapper over <see cref="LocalFileSystem.Instance"/> that
/// transparently applies registered per-file <see cref="FileTransform"/> rules on read.
/// </summary>
public sealed class TransformFileSystem : FileSystem
{
	private readonly Dictionary<string, FileTransform> transformsByFullPath;
	private readonly TransformingFileImplementation fileImplementation;

	public TransformFileSystem(IReadOnlyDictionary<string, FileTransform> transformsByPath)
	{
		ArgumentNullException.ThrowIfNull(transformsByPath);

		StringComparer comparer = OperatingSystem.IsWindows()
			? StringComparer.OrdinalIgnoreCase
			: StringComparer.Ordinal;
		transformsByFullPath = new Dictionary<string, FileTransform>(transformsByPath.Count, comparer);
		foreach ((string path, FileTransform transform) in transformsByPath)
		{
			string normalized = System.IO.Path.GetFullPath(path);
			transformsByFullPath[normalized] = transform;
		}

		fileImplementation = new TransformingFileImplementation(this);
	}

	public int TransformCount => transformsByFullPath.Count;

	public override FileImplementation File => fileImplementation;
	public override DirectoryImplementation Directory => LocalFileSystem.Instance.Directory;
	public override PathImplementation Path => LocalFileSystem.Instance.Path;

	public override string TemporaryDirectory
	{
		get => LocalFileSystem.Instance.TemporaryDirectory;
		set => LocalFileSystem.Instance.TemporaryDirectory = value;
	}

	private bool TryGetTransform(string path, [NotNullWhen(true)] out FileTransform? transform)
	{
		if (string.IsNullOrEmpty(path))
		{
			transform = null;
			return false;
		}
		try
		{
			string normalized = System.IO.Path.GetFullPath(path);
			return transformsByFullPath.TryGetValue(normalized, out transform);
		}
		catch
		{
			transform = null;
			return false;
		}
	}

	private sealed class TransformingFileImplementation(TransformFileSystem owner) : FileImplementation(owner)
	{
		public override Stream Create(string path) => LocalFileSystem.Instance.File.Create(path);

		public override void Delete(string path) => LocalFileSystem.Instance.File.Delete(path);

		public override bool Exists(string path)
		{
			if (owner.TryGetTransform(path, out FileTransform? transform))
			{
				return transform.Exists(path, LocalFileSystem.Instance);
			}
			return LocalFileSystem.Instance.File.Exists(path);
		}

		public override Stream OpenRead(string path)
		{
			if (owner.TryGetTransform(path, out FileTransform? transform))
			{
				return transform.OpenRead(path, LocalFileSystem.Instance);
			}
			return LocalFileSystem.Instance.File.OpenRead(path);
		}

		public override Stream OpenWrite(string path) => LocalFileSystem.Instance.File.OpenWrite(path);

		public override byte[] ReadAllBytes(string path)
		{
			if (!owner.TryGetTransform(path, out FileTransform? transform))
			{
				return LocalFileSystem.Instance.File.ReadAllBytes(path);
			}

			using Stream stream = transform.OpenRead(path, LocalFileSystem.Instance);
			byte[] data = new byte[stream.Length];
			stream.ReadExactly(data);
			return data;
		}

		public override string ReadAllText(string path)
		{
			if (!owner.TryGetTransform(path, out FileTransform? transform))
			{
				return LocalFileSystem.Instance.File.ReadAllText(path);
			}
			using StreamReader reader = new(transform.OpenRead(path, LocalFileSystem.Instance), Encoding.UTF8);
			return reader.ReadToEnd();
		}

		public override string ReadAllText(string path, Encoding encoding)
		{
			if (!owner.TryGetTransform(path, out FileTransform? transform))
			{
				return LocalFileSystem.Instance.File.ReadAllText(path, encoding);
			}
			using StreamReader reader = new(transform.OpenRead(path, LocalFileSystem.Instance), encoding);
			return reader.ReadToEnd();
		}

		public override void WriteAllBytes(string path, ReadOnlySpan<byte> bytes) => LocalFileSystem.Instance.File.WriteAllBytes(path, bytes);

		public override void WriteAllText(string path, ReadOnlySpan<char> contents) => LocalFileSystem.Instance.File.WriteAllText(path, contents);

		public override void WriteAllText(string path, ReadOnlySpan<char> contents, Encoding encoding) => LocalFileSystem.Instance.File.WriteAllText(path, contents, encoding);
	}
}
