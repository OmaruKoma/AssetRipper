using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace AssetRipper.IO.Files.Transforms;

public enum AesCtrMode
{
	StandardBigEndian,
	StandardLittleEndian,
	SeekableOneBasedLe64,
}

/// <summary>
/// Read-only random-access AES-CTR stream supporting standard big/little-endian 128-bit counters
/// (AES-128/AES-256) and 1-based little-endian 64-bit block counters (common SeekableAesStream layouts).
/// </summary>
public sealed class AesCtrStream : Stream
{
	private const int BlockSize = 16;
	private const int BatchBlockCount = 256;
	private const int BatchBufferSize = BatchBlockCount * BlockSize;

	private readonly Stream baseStream;
	private readonly Aes aes;
	private readonly AesCtrMode mode;
	private readonly byte[] initialCounter;
	private readonly bool leaveOpen;
	private bool disposed;

	public AesCtrStream(Stream baseStream, ReadOnlySpan<byte> key, ReadOnlySpan<byte> iv, AesCtrMode mode = AesCtrMode.StandardBigEndian, bool leaveOpen = false)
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
		if (key.Length is not (16 or 24 or 32))
		{
			throw new ArgumentException("AES key must be 16, 24, or 32 bytes.", nameof(key));
		}
		if (mode is AesCtrMode.SeekableOneBasedLe64)
		{
			if (!iv.IsEmpty && iv.Length != BlockSize)
			{
				throw new ArgumentException($"IV must be empty or {BlockSize} bytes.", nameof(iv));
			}
			initialCounter = new byte[BlockSize];
		}
		else
		{
			if (iv.Length != BlockSize)
			{
				throw new ArgumentException($"IV must be exactly {BlockSize} bytes for {mode}.", nameof(iv));
			}
			initialCounter = iv.ToArray();
		}

		this.baseStream = baseStream;
		this.mode = mode;
		this.leaveOpen = leaveOpen;
		aes = Aes.Create();
		aes.Key = key.ToArray();
		aes.Padding = PaddingMode.None;
	}

	/// <summary>
	/// Derives a symmetric key using PBKDF2-SHA1 with optional right zero-padding on short salts.
	/// </summary>
	public static byte[] DerivePbkdf2Sha1Key(
		string password,
		string salt,
		int iterations = 1000,
		int minSaltLength = 8,
		int keySizeBytes = 32)
	{
		ArgumentNullException.ThrowIfNull(password);
		ArgumentNullException.ThrowIfNull(salt);
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(iterations);
		ArgumentOutOfRangeException.ThrowIfNegative(minSaltLength);
		if (keySizeBytes is not (16 or 24 or 32))
		{
			throw new ArgumentException("Derived AES key size must be 16, 24, or 32 bytes.", nameof(keySizeBytes));
		}

		string paddedSalt = salt.Trim();
		while (paddedSalt.Length < minSaltLength)
		{
			paddedSalt += '0';
		}

		byte[] passwordBytes = Encoding.UTF8.GetBytes(password.Trim());
		byte[] saltBytes = Encoding.UTF8.GetBytes(paddedSalt);
		return Rfc2898DeriveBytes.Pbkdf2(passwordBytes, saltBytes, iterations, HashAlgorithmName.SHA1, keySizeBytes);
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

		XorKeystreamInPlace(buffer[..bytesRead], startPos);
		return bytesRead;
	}

	public override void SetLength(long value) => throw new NotSupportedException();
	public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	public override void Write(ReadOnlySpan<byte> buffer) => throw new NotSupportedException();

	private void XorKeystreamInPlace(Span<byte> data, long startPos)
	{
		Span<byte> counterBatch = stackalloc byte[BatchBufferSize];
		Span<byte> keystreamBatch = stackalloc byte[BatchBufferSize];

		long currentBlock = startPos >> 4;
		int blockOffset = (int)(startPos & 15);
		int dataOffset = 0;
		int remaining = data.Length;

		while (remaining > 0)
		{
			long lastBlockNeeded = (startPos + dataOffset + remaining - 1) >> 4;
			long blocksRemaining = lastBlockNeeded - currentBlock + 1;
			int batchBlocks = (int)Math.Min(blocksRemaining, BatchBlockCount);
			int batchBytes = batchBlocks * BlockSize;

			Span<byte> counters = counterBatch[..batchBytes];
			FillCounters(counters, currentBlock, batchBlocks);

			Span<byte> keystream = keystreamBatch[..batchBytes];
			aes.EncryptEcb(counters, keystream, PaddingMode.None);

			int available = batchBytes - blockOffset;
			int toProcess = Math.Min(remaining, available);
			Span<byte> target = data.Slice(dataOffset, toProcess);
			ReadOnlySpan<byte> ks = keystream.Slice(blockOffset, toProcess);

			for (int i = 0; i < toProcess; i++)
			{
				target[i] ^= ks[i];
			}

			dataOffset += toProcess;
			remaining -= toProcess;
			currentBlock += batchBlocks;
			blockOffset = 0;
		}
	}

	private void FillCounters(Span<byte> counters, long firstBlock, int blockCount)
	{
		switch (mode)
		{
			case AesCtrMode.SeekableOneBasedLe64:
				counters.Clear();
				for (int i = 0; i < blockCount; i++)
				{
					BinaryPrimitives.WriteInt64LittleEndian(counters.Slice(i * BlockSize, sizeof(long)), firstBlock + i + 1);
				}
				break;

			case AesCtrMode.StandardBigEndian:
				for (int i = 0; i < blockCount; i++)
				{
					Span<byte> block = counters.Slice(i * BlockSize, BlockSize);
					initialCounter.CopyTo(block);
					AddBigEndian(block, (ulong)(firstBlock + i));
				}
				break;

			case AesCtrMode.StandardLittleEndian:
				for (int i = 0; i < blockCount; i++)
				{
					Span<byte> block = counters.Slice(i * BlockSize, BlockSize);
					initialCounter.CopyTo(block);
					AddLittleEndian(block, (ulong)(firstBlock + i));
				}
				break;

			default:
				throw new ArgumentOutOfRangeException(nameof(mode));
		}
	}

	private static void AddBigEndian(Span<byte> counter, ulong addend)
	{
		unchecked
		{
			ulong carry = addend;
			for (int i = BlockSize - 1; i >= 0 && carry != 0; i--)
			{
				ulong sum = counter[i] + (carry & 0xFF);
				counter[i] = (byte)sum;
				carry = (carry >> 8) + (sum >> 8);
			}
		}
	}

	private static void AddLittleEndian(Span<byte> counter, ulong addend)
	{
		unchecked
		{
			ulong carry = addend;
			for (int i = 0; i < BlockSize && carry != 0; i++)
			{
				ulong sum = counter[i] + (carry & 0xFF);
				counter[i] = (byte)sum;
				carry = (carry >> 8) + (sum >> 8);
			}
		}
	}

	protected override void Dispose(bool disposing)
	{
		if (!disposed)
		{
			disposed = true;
			if (disposing)
			{
				aes.Dispose();
				if (!leaveOpen)
				{
					baseStream.Dispose();
				}
			}
		}
		base.Dispose(disposing);
	}
}
