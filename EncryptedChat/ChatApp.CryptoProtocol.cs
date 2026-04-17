using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal sealed partial class ChatApp
{
	private async Task SendPlaintextAsync(string message)
	{
		if (string.IsNullOrWhiteSpace(message))
		{
			throw new InvalidOperationException("Usage: send <message>");
		}

		EnsureConnected();
		var envelope = new ChatEnvelope
		{
			Type = MessageType.PlainText,
			SenderId = _nodeId,
			TimestampUtc = DateTimeOffset.UtcNow,
			Data = new Dictionary<string, string> { ["message"] = message }
		};

		await SendEnvelopeAsync(envelope);
		Console.WriteLine($"[plain][you] {message}");
	}

	private async Task InitiatePublicKeyExchangeAsync()
	{
		EnsureConnected();

		EnsureMyRsa();
		var publicKey = _myRsa!.ExportRSAPublicKeyPem();
		var fingerprint = ComputeSha256Hex(Encoding.UTF8.GetBytes(publicKey));

		var envelope = new ChatEnvelope
		{
			Type = MessageType.PublicKeyInit,
			SenderId = _nodeId,
			TimestampUtc = DateTimeOffset.UtcNow,
			Data = new Dictionary<string, string>
			{
				["publicKeyPem"] = publicKey,
				["fingerprint"] = fingerprint
			}
		};

		await SendEnvelopeAsync(envelope);
		Console.WriteLine($"[keyx] Sent my public key. Fingerprint: {fingerprint}");
	}

	private async Task InitiateSessionKeyExchangeAsync()
	{
		EnsureConnected();
		EnsureMyRsa();

		if (_peerRsa is null)
		{
			throw new InvalidOperationException("Peer public key is missing. Run key exchange first.");
		}

		var aesKey = RandomNumberGenerator.GetBytes(32);
		var sessionId = Guid.NewGuid().ToString("N");
		var createdAt = DateTimeOffset.UtcNow.ToString("O");

		var package = new SessionKeyPackage
		{
			SessionId = sessionId,
			KeyBase64 = Convert.ToBase64String(aesKey),
			CreatedAtUtc = createdAt
		};
		var packageJson = JsonSerializer.Serialize(package, _jsonOptions);
		var packageBytes = Encoding.UTF8.GetBytes(packageJson);

		var encrypted = _peerRsa.Encrypt(packageBytes, RSAEncryptionPadding.OaepSHA256);
		var signature = _myRsa!.SignData(encrypted, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

		var envelope = new ChatEnvelope
		{
			Type = MessageType.SessionKeyExchange,
			SenderId = _nodeId,
			TimestampUtc = DateTimeOffset.UtcNow,
			Data = new Dictionary<string, string>
			{
				["encryptedPackage"] = Convert.ToBase64String(encrypted),
				["signature"] = Convert.ToBase64String(signature)
			}
		};

		await SendEnvelopeAsync(envelope);

		_sessionKey = aesKey;
		_lastSessionId = sessionId;
		_outgoingSequence = 0;
		Console.WriteLine($"[sessionkey] Shared AES-256 key sent securely. Session: {sessionId}");
	}

	private async Task SendEncryptedAsync(string message)
	{
		EnsureConnected();

		if (string.IsNullOrWhiteSpace(message))
		{
			throw new InvalidOperationException("Usage: esend <message>");
		}

		if (_sessionKey is null || string.IsNullOrWhiteSpace(_lastSessionId))
		{
			throw new InvalidOperationException("Session key not established. Run sessionkey first.");
		}

		var nonce = RandomNumberGenerator.GetBytes(12);
		var plaintext = Encoding.UTF8.GetBytes(message);
		var ciphertext = new byte[plaintext.Length];
		var tag = new byte[16];
		var seq = Interlocked.Increment(ref _outgoingSequence);
		var aad = Encoding.UTF8.GetBytes($"{_lastSessionId}:{seq}:{_nodeId}");

		using var aes = new AesGcm(_sessionKey, 16);
		aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);

		var envelope = new ChatEnvelope
		{
			Type = MessageType.EncryptedChat,
			SenderId = _nodeId,
			TimestampUtc = DateTimeOffset.UtcNow,
			Data = new Dictionary<string, string>
			{
				["sessionId"] = _lastSessionId,
				["sequence"] = seq.ToString(),
				["nonce"] = Convert.ToBase64String(nonce),
				["ciphertext"] = Convert.ToBase64String(ciphertext),
				["tag"] = Convert.ToBase64String(tag)
			}
		};

		await SendEnvelopeAsync(envelope);
		Console.WriteLine("[enc][you] message sent");
	}

	private async Task HandleIncomingEnvelopeAsync(ChatEnvelope envelope)
	{
		switch (envelope.Type)
		{
			case MessageType.System:
				Console.WriteLine($"[system][{envelope.SenderId}] {ReadField(envelope, "message")}");
				return;

			case MessageType.PlainText:
				Console.WriteLine($"[plain][{envelope.SenderId}] {ReadField(envelope, "message")}");
				return;

			case MessageType.PublicKeyInit:
				await HandlePublicKeyInitAsync(envelope);
				return;

			case MessageType.PublicKeyResponse:
				HandlePublicKeyResponse(envelope);
				return;

			case MessageType.SessionKeyExchange:
				HandleSessionKeyExchange(envelope);
				return;

			case MessageType.EncryptedChat:
				HandleEncryptedChat(envelope);
				return;

			default:
				Console.WriteLine("[proto] Ignored unsupported message type.");
				return;
		}
	}

	private async Task HandlePublicKeyInitAsync(ChatEnvelope envelope)
	{
		var peerPem = ReadField(envelope, "publicKeyPem");
		ImportPeerRsa(peerPem);

		EnsureMyRsa();
		var myPem = _myRsa!.ExportRSAPublicKeyPem();
		var myFingerprint = ComputeSha256Hex(Encoding.UTF8.GetBytes(myPem));

		Console.WriteLine($"[keyx] Received peer public key from {envelope.SenderId}");
		Console.WriteLine($"[keyx] Peer fingerprint: {ReadField(envelope, "fingerprint")}");
		Console.WriteLine("[keyx] Verify this out-of-band if required.");

		var response = new ChatEnvelope
		{
			Type = MessageType.PublicKeyResponse,
			SenderId = _nodeId,
			TimestampUtc = DateTimeOffset.UtcNow,
			Data = new Dictionary<string, string>
			{
				["publicKeyPem"] = myPem,
				["fingerprint"] = myFingerprint
			}
		};
		await SendEnvelopeAsync(response);
		Console.WriteLine($"[keyx] Sent my public key response. Fingerprint: {myFingerprint}");
	}

	private void HandlePublicKeyResponse(ChatEnvelope envelope)
	{
		var peerPem = ReadField(envelope, "publicKeyPem");
		ImportPeerRsa(peerPem);
		Console.WriteLine($"[keyx] Received peer response from {envelope.SenderId}");
		Console.WriteLine($"[keyx] Peer fingerprint: {ReadField(envelope, "fingerprint")}");
		Console.WriteLine("[keyx] Verify this out-of-band if required.");
	}

	private void HandleSessionKeyExchange(ChatEnvelope envelope)
	{
		EnsureMyRsa();

		if (_peerRsa is null)
		{
			Console.WriteLine("[sessionkey] Rejected: peer public key missing.");
			return;
		}

		var encrypted = Convert.FromBase64String(ReadField(envelope, "encryptedPackage"));
		var signature = Convert.FromBase64String(ReadField(envelope, "signature"));

		var ok = _peerRsa.VerifyData(encrypted, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
		if (!ok)
		{
			Console.WriteLine("[sessionkey] Rejected: signature validation failed.");
			return;
		}

		var packageJson = Encoding.UTF8.GetString(_myRsa!.Decrypt(encrypted, RSAEncryptionPadding.OaepSHA256));
		var package = JsonSerializer.Deserialize<SessionKeyPackage>(packageJson, _jsonOptions)
			?? throw new InvalidOperationException("Session package was invalid.");

		if (!DateTimeOffset.TryParse(package.CreatedAtUtc, out var createdAt))
		{
			Console.WriteLine("[sessionkey] Rejected: invalid timestamp.");
			return;
		}

		if (DateTimeOffset.UtcNow - createdAt > TimeSpan.FromMinutes(10))
		{
			Console.WriteLine("[sessionkey] Rejected: stale session package.");
			return;
		}

		_sessionKey = Convert.FromBase64String(package.KeyBase64);
		_lastSessionId = package.SessionId;
		_outgoingSequence = 0;

		Console.WriteLine($"[sessionkey] Accepted secure AES-256 key. Session: {package.SessionId}");
	}

	private void HandleEncryptedChat(ChatEnvelope envelope)
	{
		if (_sessionKey is null || string.IsNullOrWhiteSpace(_lastSessionId))
		{
			Console.WriteLine("[enc] Rejected encrypted message: no active session key.");
			return;
		}

		var sessionId = ReadField(envelope, "sessionId");
		if (!string.Equals(sessionId, _lastSessionId, StringComparison.Ordinal))
		{
			Console.WriteLine("[enc] Rejected encrypted message: unknown session.");
			return;
		}

		if (!long.TryParse(ReadField(envelope, "sequence"), out var seq))
		{
			Console.WriteLine("[enc] Rejected encrypted message: invalid sequence.");
			return;
		}

		var nonce = Convert.FromBase64String(ReadField(envelope, "nonce"));
		var ciphertext = Convert.FromBase64String(ReadField(envelope, "ciphertext"));
		var tag = Convert.FromBase64String(ReadField(envelope, "tag"));
		var plaintext = new byte[ciphertext.Length];
		var aad = Encoding.UTF8.GetBytes($"{sessionId}:{seq}:{envelope.SenderId}");

		try
		{
			using var aes = new AesGcm(_sessionKey, 16);
			aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
			Console.WriteLine($"[enc][{envelope.SenderId}] {Encoding.UTF8.GetString(plaintext)}");
		}
		catch (CryptographicException)
		{
			Console.WriteLine("[enc] Rejected encrypted message: integrity check failed.");
		}
	}
}
