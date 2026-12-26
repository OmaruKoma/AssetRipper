namespace AssetRipper.IO.Files.Transforms;

/// <summary>
/// Read-only seekable stream that XORs bytes with a repeating key, optionally limited
/// to the first <paramref name="maxBytes"/> bytes of the file.
/// </summary>
public sealed class XorTransformStream : Stream
{
	private readonly Stream baseStream;
	private readonly byte[] key;
	private readonly long? maxBytes;
	private readonly bool leaveOpen;
	private bool disposed;

	public XorTransformStream(Stream baseStream, ReadOnlySpan<byte> key, long? maxBytes = null, bool leaveOpen = false)
	{
		ArgumentNullException.ThrowIfNull(baseStream);
		if (!baseStream.CanRead)
		{
			throw new ArgumentException("Base stream must be readable.", nameof(baseStream));
		}
		if (!baseStream.CanSeek)
		{
			throw new ArgumentException("Base stream must be seekable.", nameof(baseStream));
		}
		if (key.IsEmpty)
		{
			throw new ArgumentException("XOR key must not be empty.", nameof(key));
		}
		if (maxBytes is < 0)
		{
			throw new ArgumentOutOfRangeException(nameof(maxBytes), "maxBytes must be non-negative.");
		}

		this.baseStream = baseStream;
		this.key = key.ToArray();
		this.maxBytes = maxBytes;
		this.leaveOpen = leaveOpen;
	}

	public override bool CanRead => !disposed;
	public override bool CanSeek => !disposed;
	public override bool CanWrite => false;

	public override long Length
	{
		get
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			return baseStream.Length;
		}
	}

	public override long Position
	{
		get
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			return baseStream.Position;
		}
		set
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			baseStream.Position = value;
		}
	}

	public override void Flush()
	{
		ObjectDisposedException.ThrowIf(disposed, this);
	}

	public override long Seek(long offset, SeekOrigin origin)
	{
		ObjectDisposedException.ThrowIf(disposed, this);
		return baseStream.Seek(offset, origin);
	}

	public override int Read(byte[] buffer, int offset, int count)
	{
		ValidateBufferArguments(buffer, offset, count);
		return Read(buffer.AsSpan(offset, count));
	}

	public override int Read(Span<byte> buffer)
	{
		ObjectDisposedException.ThrowIf(disposed, this);
		if (buffer.IsEmpty)
		{
			return 0;
		}

		long startPos = baseStream.Position;
		int bytesRead = baseStream.Read(buffer);
		if (bytesRead <= 0)
		{
			return bytesRead;
		}

		int toXor = bytesRead;
		if (maxBytes.HasValue)
		{
			long limit = maxBytes.Value;
			if (startPos >= limit)
			{
				return bytesRead;
			}
			long remainingInRange = limit - startPos;
			if (remainingInRange < toXor)
			{
				toXor = (int)remainingInRange;
			}
		}

		int keyLen = key.Length;
		int keyOffset = (int)(startPos % keyLen);
		for (int i = 0; i < toXor; i++)
		{
			buffer[i] ^= key[keyOffset];
			keyOffset++;
			if (keyOffset == keyLen)
			{
				keyOffset = 0;
			}
		}

		return bytesRead;
	}

	public override void SetLength(long value) => throw new NotSupportedException();
	public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	public override void Write(ReadOnlySpan<byte> buffer) => throw new NotSupportedException();

	protected override void Dispose(bool disposing)
	{
		if (!disposed)
		{
			disposed = true;
			if (disposing && !leaveOpen)
			{
				baseStream.Dispose();
			}
		}
		base.Dispose(disposing);
	}
}
