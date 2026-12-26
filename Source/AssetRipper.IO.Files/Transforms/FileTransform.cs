namespace AssetRipper.IO.Files.Transforms;

/// <summary>
/// Describes a transparent read transform applied to a single file path by <see cref="TransformFileSystem"/>.
/// </summary>
public abstract record FileTransform
{
	public abstract Stream OpenRead(string originalPath, FileSystem innerFileSystem);

	public virtual bool Exists(string originalPath, FileSystem innerFileSystem)
	{
		return innerFileSystem.File.Exists(originalPath);
	}
}

/// <summary>
/// Skips a fixed number of leading bytes (e.g., dummy bundle header).
/// </summary>
public sealed record StripPrefixTransform(long Offset) : FileTransform
{
	public override Stream OpenRead(string originalPath, FileSystem innerFileSystem)
	{
		if (Offset < 0)
		{
			throw new ArgumentOutOfRangeException(nameof(Offset), "Offset must be non-negative.");
		}
		Stream raw = innerFileSystem.File.OpenRead(originalPath);
		try
		{
			return new OffsetViewStream(raw, Offset);
		}
		catch
		{
			raw.Dispose();
			throw;
		}
	}
}

/// <summary>
/// XORs bytes with a repeating key, optionally limited to the first <see cref="MaxBytes"/> bytes.
/// </summary>
public sealed record XorTransform(byte[] Key, long? MaxBytes = null) : FileTransform
{
	public override Stream OpenRead(string originalPath, FileSystem innerFileSystem)
	{
		Stream raw = innerFileSystem.File.OpenRead(originalPath);
		try
		{
			return new XorTransformStream(raw, Key, MaxBytes);
		}
		catch
		{
			raw.Dispose();
			throw;
		}
	}
}

/// <summary>
/// Decrypts a file on the fly using standard AES-CTR (big-endian or little-endian 128-bit counter).
/// </summary>
public sealed record AesCtrTransform(byte[] Key, byte[] Iv, AesCtrMode Mode = AesCtrMode.StandardBigEndian) : FileTransform
{
	public override Stream OpenRead(string originalPath, FileSystem innerFileSystem)
	{
		Stream raw = innerFileSystem.File.OpenRead(originalPath);
		try
		{
			return new AesCtrStream(raw, Key, Iv, Mode);
		}
		catch
		{
			raw.Dispose();
			throw;
		}
	}
}

/// <summary>
/// Decrypts a file on the fly using a 1-based little-endian 64-bit block counter AES-CTR stream.
/// </summary>
public sealed record AesCtrSeekableTransform(byte[] Key) : FileTransform
{
	public override Stream OpenRead(string originalPath, FileSystem innerFileSystem)
	{
		Stream raw = innerFileSystem.File.OpenRead(originalPath);
		try
		{
			return new AesCtrStream(raw, Key, ReadOnlySpan<byte>.Empty, AesCtrMode.SeekableOneBasedLe64);
		}
		catch
		{
			raw.Dispose();
			throw;
		}
	}
}

/// <summary>
/// Transparently redirects reads for an encrypted file to a decrypted file produced externally.
/// </summary>
public sealed record RedirectTransform(string TargetPath) : FileTransform
{
	public override Stream OpenRead(string originalPath, FileSystem innerFileSystem)
	{
		return innerFileSystem.File.OpenRead(TargetPath);
	}

	public override bool Exists(string originalPath, FileSystem innerFileSystem)
	{
		return innerFileSystem.File.Exists(TargetPath);
	}
}
