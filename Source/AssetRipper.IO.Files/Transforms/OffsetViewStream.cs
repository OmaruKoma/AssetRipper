namespace AssetRipper.IO.Files.Transforms;

/// <summary>
/// Read-only seekable stream presenting a suffix of a base stream starting at <paramref name="offset"/>
/// as positions <c>[0 .. Length)</c>. Useful for stripping fake bundle headers with zero disk copies.
/// </summary>
public sealed class OffsetViewStream : Stream
{
	private readonly Stream baseStream;
	private readonly long startOffset;
	private readonly bool leaveOpen;
	private bool disposed;

	public OffsetViewStream(Stream baseStream, long offset, bool leaveOpen = false)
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
		ArgumentOutOfRangeException.ThrowIfNegative(offset);
		if (offset > baseStream.Length)
		{
			throw new ArgumentOutOfRangeException(nameof(offset), "Offset exceeds base stream length.");
		}

		this.baseStream = baseStream;
		startOffset = offset;
		this.leaveOpen = leaveOpen;
		baseStream.Position = offset;
	}

	public override bool CanRead => !disposed;
	public override bool CanSeek => !disposed;
	public override bool CanWrite => false;

	public override long Length
	{
		get
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			return baseStream.Length - startOffset;
		}
	}

	public override long Position
	{
		get
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			return baseStream.Position - startOffset;
		}
		set
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			ArgumentOutOfRangeException.ThrowIfNegative(value);
			baseStream.Position = startOffset + value;
		}
	}

	public override void Flush()
	{
		ObjectDisposedException.ThrowIf(disposed, this);
	}

	public override long Seek(long offset, SeekOrigin origin)
	{
		ObjectDisposedException.ThrowIf(disposed, this);
		long target = origin switch
		{
			SeekOrigin.Begin => offset,
			SeekOrigin.Current => Position + offset,
			SeekOrigin.End => Length + offset,
			_ => throw new ArgumentOutOfRangeException(nameof(origin)),
		};
		if (target < 0)
		{
			throw new IOException("Attempted to seek before the beginning of the stream.");
		}
		Position = target;
		return target;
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
		return baseStream.Read(buffer);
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
