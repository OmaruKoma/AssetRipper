using AssetRipper.IO.Files.BundleFiles;
using AssetRipper.IO.Files.Streams.Smart;
using AssetRipper.IO.Files.Transforms;

namespace AssetRipper.IO.Files.Tests.Transforms;

public class TransformFileSystemTests
{
	private const string TestPasswordWithWhitespace = "  きUbあｲサｵﾍなユうる  ";
	private const string TestShortHash = "123";
	private const int TestPayloadLength = 8203;

	private static byte[] BuildDeterministicPayload(int size)
	{
		byte[] buf = new byte[size];
		byte[] magic = [.. "UnityFS\0\0\0\0"u8, 0x08, .. "5.x.x\0"u8, .. "2022.3.10f1\0"u8];
		magic.CopyTo(buf, 0);
		for (int i = magic.Length; i < size; i++)
		{
			buf[i] = (byte)((i * 37 + 13) & 0xFF);
		}
		return buf;
	}

	[Test]
	public async Task OffsetViewStreamStripsPrefixAndSupportsSeeking()
	{
		byte[] plain = BuildDeterministicPayload(512);
		byte[] prefixed = [.. "FAKE_BUNDLE_HDR_"u8, .. plain];

		using MemoryStream raw = new(prefixed, writable: false);
		using OffsetViewStream view = new(raw, 16);

		await Assert.That(view.Length).IsEqualTo(plain.Length);
		await Assert.That(view.Position).IsEqualTo(0);

		byte[] head = new byte[7];
		view.ReadExactly(head);
		await Assert.That(head.SequenceEqual("UnityFS"u8)).IsTrue();

		view.Seek(-20, SeekOrigin.End);
		byte[] tail = new byte[20];
		view.ReadExactly(tail);
		await Assert.That(tail.SequenceEqual(plain.AsSpan(plain.Length - 20, 20))).IsTrue();
		await Assert.That(view.ReadByte()).IsEqualTo(-1);

		view.Seek(-plain.Length, SeekOrigin.Current);
		byte[] full = new byte[plain.Length];
		view.ReadExactly(full);
		await Assert.That(full.SequenceEqual(plain)).IsTrue();
	}

	[Test]
	public async Task XorTransformStreamHandlesFullAndMaxBytesWithSeeking()
	{
		byte[] plain = BuildDeterministicPayload(512);
		byte[] key = [0xDE, 0xAD, 0xBE, 0xEF, 0x42];

		byte[] partialCipher = (byte[])plain.Clone();
		for (int i = 0; i < 64; i++)
		{
			partialCipher[i] ^= key[i % key.Length];
		}

		using MemoryStream raw = new(partialCipher, writable: false);
		using XorTransformStream xor = new(raw, key, maxBytes: 64);

		// Read straddling the maxBytes boundary (60..76).
		xor.Seek(60, SeekOrigin.Begin);
		byte[] straddle = new byte[16];
		xor.ReadExactly(straddle);
		await Assert.That(straddle.SequenceEqual(plain.AsSpan(60, 16))).IsTrue();

		// Full read from 0.
		xor.Seek(0, SeekOrigin.Begin);
		byte[] roundtrip = new byte[plain.Length];
		xor.ReadExactly(roundtrip);
		await Assert.That(roundtrip.SequenceEqual(plain)).IsTrue();

		// Unbounded XOR roundtrip.
		byte[] fullCipher = (byte[])plain.Clone();
		for (int i = 0; i < fullCipher.Length; i++)
		{
			fullCipher[i] ^= key[i % key.Length];
		}
		using MemoryStream fullRaw = new(fullCipher, writable: false);
		using XorTransformStream fullXor = new(fullRaw, key);
		byte[] fullOut = new byte[plain.Length];
		fullXor.ReadExactly(fullOut);
		await Assert.That(fullOut.SequenceEqual(plain)).IsTrue();
	}

	[Test]
	public async Task AesCtrSeekableMatchesKnownVectorAndRandomSeeks()
	{
		byte[] expectedHead = Convert.FromHexString("a517b170af51b6193eb9ecb6ee09646f532380fc7d51bae0800998de68ab5f91");
		byte[] expectedMid = Convert.FromHexString("61b2af542905ff685ea40a04de748501");
		byte[] expectedTail = Convert.FromHexString("9478c61aa6b2e0906b7a3d64d9");

		byte[] payload = BuildDeterministicPayload(TestPayloadLength);
		byte[] key = AesCtrStream.DerivePbkdf2Sha1Key(TestPasswordWithWhitespace, TestShortHash);
		byte[] keyPadded = AesCtrStream.DerivePbkdf2Sha1Key(TestPasswordWithWhitespace.Trim(), "12300000");
		await Assert.That(key.SequenceEqual(keyPadded)).IsTrue();

		using MemoryStream source = new(payload, writable: false);
		using AesCtrStream enc = new(source, key, ReadOnlySpan<byte>.Empty, AesCtrMode.SeekableOneBasedLe64);
		byte[] cipher = new byte[payload.Length];
		enc.ReadExactly(cipher);

		await Assert.That(cipher.AsSpan(0, 32).SequenceEqual(expectedHead)).IsTrue();
		await Assert.That(cipher.AsSpan(4090, 16).SequenceEqual(expectedMid)).IsTrue();
		await Assert.That(cipher.AsSpan(8190, 13).SequenceEqual(expectedTail)).IsTrue();

		using MemoryStream cipherStream = new(cipher, writable: false);
		using AesCtrStream dec = new(cipherStream, key, ReadOnlySpan<byte>.Empty, AesCtrMode.SeekableOneBasedLe64);

		int[] offsets = [0, 1, 7, 15, 16, 17, 31, 4095, 4096, 4097, 8190, 8202];
		foreach (int offset in offsets)
		{
			dec.Seek(offset, SeekOrigin.Begin);
			int len = Math.Min(37, payload.Length - offset);
			byte[] slice = new byte[len];
			dec.ReadExactly(slice);
			await Assert.That(slice.SequenceEqual(payload.AsSpan(offset, len))).IsTrue();
		}
	}

	[Test]
	public async Task AesCtrStandardModesRoundtripAndCarryAcrossBlocks()
	{
		byte[] payload = BuildDeterministicPayload(4500);
		byte[] key128 = Convert.FromHexString("00112233445566778899aabbccddeeff");
		byte[] key256 = Convert.FromHexString("00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff");
		// IV near carry boundary to verify big-endian & little-endian counter carry with checked builds.
		byte[] iv = Convert.FromHexString("ffffffffffffffffffffffffffffffff");

		foreach ((byte[] key, AesCtrMode mode) in new[]
		{
			(key128, AesCtrMode.StandardBigEndian),
			(key256, AesCtrMode.StandardBigEndian),
			(key128, AesCtrMode.StandardLittleEndian),
			(key256, AesCtrMode.StandardLittleEndian),
		})
		{
			byte[] cipher = new byte[payload.Length];
			using (MemoryStream src = new(payload, writable: false))
			using (AesCtrStream enc = new(src, key, iv, mode))
			{
				enc.ReadExactly(cipher);
			}

			using MemoryStream cStream = new(cipher, writable: false);
			using AesCtrStream dec = new(cStream, key, iv, mode);
			dec.Seek(4093, SeekOrigin.Begin);
			byte[] tail = new byte[payload.Length - 4093];
			dec.ReadExactly(tail);
			await Assert.That(tail.SequenceEqual(payload.AsSpan(4093))).IsTrue();

			dec.Seek(0, SeekOrigin.Begin);
			byte[] full = new byte[payload.Length];
			dec.ReadExactly(full);
			await Assert.That(full.SequenceEqual(payload)).IsTrue();
		}
	}

	[Test]
	public async Task TransformFileSystemSupportsAllFiveTransformsAndPassthrough()
	{
		string tempDir = Path.Combine(Path.GetTempPath(), $"ar-transform-test-{Guid.NewGuid():N}");
		Directory.CreateDirectory(tempDir);
		try
		{
			byte[] plain = BuildDeterministicPayload(1024);

			// 1. strip_prefix
			string prefixPath = Path.Combine(tempDir, "prefix.bundle");
			await File.WriteAllBytesAsync(prefixPath, [.. "FAKE_BUNDLE_HDR_"u8, .. plain]);

			// 2. xor (header-only)
			byte[] xorKey = [0xAA, 0x55, 0x11];
			byte[] xorData = (byte[])plain.Clone();
			for (int i = 0; i < 32; i++) xorData[i] ^= xorKey[i % xorKey.Length];
			string xorPath = Path.Combine(tempDir, "xor.bundle");
			await File.WriteAllBytesAsync(xorPath, xorData);

			// 3. aes_ctr (standard big-endian)
			byte[] ctrKey = Convert.FromHexString("0102030405060708090a0b0c0d0e0f10");
			byte[] ctrIv = Convert.FromHexString("100f0e0d0c0b0a090807060504030201");
			byte[] ctrData = new byte[plain.Length];
			using (MemoryStream ms = new(plain, writable: false))
			using (AesCtrStream enc = new(ms, ctrKey, ctrIv, AesCtrMode.StandardBigEndian))
			{
				enc.ReadExactly(ctrData);
			}
			string ctrPath = Path.Combine(tempDir, "ctr.bundle");
			await File.WriteAllBytesAsync(ctrPath, ctrData);

			// 4. aes_ctr_seekable
			byte[] seekKey = AesCtrStream.DerivePbkdf2Sha1Key("secret", "-1441731759");
			byte[] seekData = new byte[plain.Length];
			using (MemoryStream ms = new(plain, writable: false))
			using (AesCtrStream enc = new(ms, seekKey, ReadOnlySpan<byte>.Empty, AesCtrMode.SeekableOneBasedLe64))
			{
				enc.ReadExactly(seekData);
			}
			string seekPath = Path.Combine(tempDir, "-1441731759");
			await File.WriteAllBytesAsync(seekPath, seekData);

			// 5. redirect
			string origRedirectPath = Path.Combine(tempDir, "opaque.pak");
			string targetRedirectPath = Path.Combine(tempDir, "opaque.decrypted.bundle");
			await File.WriteAllBytesAsync(origRedirectPath, [1, 2, 3, 4]);
			await File.WriteAllBytesAsync(targetRedirectPath, plain);

			// 6. passthrough (unmapped)
			string plainPath = Path.Combine(tempDir, "plain.bundle");
			await File.WriteAllBytesAsync(plainPath, plain);

			Dictionary<string, FileTransform> map = new()
			{
				[prefixPath] = new StripPrefixTransform(16),
				[xorPath] = new XorTransform(xorKey, MaxBytes: 32),
				[ctrPath] = new AesCtrTransform(ctrKey, ctrIv, AesCtrMode.StandardBigEndian),
				[seekPath] = new AesCtrSeekableTransform(seekKey),
				[origRedirectPath] = new RedirectTransform(targetRedirectPath),
			};
			TransformFileSystem fs = new(map);

			foreach (string p in new[] { prefixPath, xorPath, ctrPath, seekPath, origRedirectPath })
			{
				await Assert.That(BundleHeader.IsBundleHeader(p, LocalFileSystem.Instance)).IsFalse();
				await Assert.That(BundleHeader.IsBundleHeader(p, fs)).IsTrue();
				await Assert.That(fs.File.ReadAllBytes(p).SequenceEqual(plain)).IsTrue();
				using SmartStream s = SmartStream.OpenRead(p, fs);
				byte[] buf = new byte[plain.Length];
				s.ReadExactly(buf);
				await Assert.That(buf.SequenceEqual(plain)).IsTrue();
			}

			await Assert.That(BundleHeader.IsBundleHeader(plainPath, fs)).IsTrue();
			await Assert.That(fs.File.ReadAllBytes(plainPath).SequenceEqual(plain)).IsTrue();
		}
		finally
		{
			Directory.Delete(tempDir, recursive: true);
		}
	}
}
