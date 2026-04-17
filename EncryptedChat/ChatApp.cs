using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

internal sealed partial class ChatApp
{
	private readonly string _nodeId = $"node-{Environment.MachineName}-{Guid.NewGuid().ToString("N")[..8]}";
	private readonly JsonSerializerOptions _jsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
	private readonly object _sendLock = new();

	private TcpListener? _listener;
	private TcpClient? _client;
	private StreamReader? _reader;
	private StreamWriter? _writer;
	private CancellationTokenSource _ioCts = new();

	private RSA? _myRsa;
	private RSA? _peerRsa;
	private byte[]? _sessionKey;
	private long _outgoingSequence;
	private string? _lastSessionId;

	private static readonly string[] HelpLines =
	[
		"listen <port>                Start listener and wait for one incoming connection",
		"connect <ip> <port>          Connect to the peer listener",
		"send <message>               Send plaintext message",
		"keyx                         Initiate RSA public key exchange",
		"sessionkey                   Initiate signed AES-256 session key exchange",
		"esend <message>              Send AES-GCM encrypted message",
		"status                       Show current state",
		"exit                         Close and quit"
	];

	public async Task RunAsync()
	{
		PrintBanner();

		while (true)
		{
			Console.Write("> ");
			var raw = Console.ReadLine();

			if (string.IsNullOrWhiteSpace(raw))
			{
				continue;
			}

			var input = raw.Trim();
			var spaceIndex = input.IndexOf(' ');
			var command = (spaceIndex >= 0 ? input[..spaceIndex] : input).ToLowerInvariant();
			var args = spaceIndex >= 0 ? input[(spaceIndex + 1)..].Trim() : string.Empty;

			try
			{
				switch (command)
				{
					case "help":
						PrintHelp();
						break;
					case "listen":
						await HandleListenAsync(args);
						break;
					case "connect":
						await HandleConnectAsync(args);
						break;
					case "send":
						await SendPlaintextAsync(args);
						break;
					case "keyx":
						await InitiatePublicKeyExchangeAsync();
						break;
					case "sessionkey":
						await InitiateSessionKeyExchangeAsync();
						break;
					case "esend":
						await SendEncryptedAsync(args);
						break;
					case "status":
						PrintStatus();
						break;
					case "exit":
						await ShutdownAsync();
						return;
					default:
						Console.WriteLine("Unknown command. Type 'help' for supported commands.");
						break;
				}
			}
			catch (Exception ex)
			{
				Console.WriteLine($"[error] {ex.Message}");
			}
		}
	}

	private static void PrintBanner()
	{
		Console.WriteLine("Encrypted Chat - CSE722 Project 1 - Id: 1000060097");
		Console.WriteLine("Type 'help' for commands.");
	}

	private static void PrintHelp()
	{
		foreach (var line in HelpLines)
		{
			Console.WriteLine(line);
		}
	}

	private void PrintStatus()
	{
		Console.WriteLine($"NodeId: {_nodeId}");
		Console.WriteLine($"Connected: {_client is not null}");
		Console.WriteLine($"HaveMyRSA: {_myRsa is not null}");
		Console.WriteLine($"HavePeerRSA: {_peerRsa is not null}");
		Console.WriteLine($"HaveSessionKey: {_sessionKey is not null}");
		Console.WriteLine($"SessionId: {_lastSessionId ?? "<none>"}");
	}

	private void EnsureConnected()
	{
		if (_client is null || _writer is null)
		{
			throw new InvalidOperationException("Not connected. Use listen/connect first.");
		}
	}

	private void EnsureMyRsa()
	{
		_myRsa ??= RSA.Create(2048);
	}

	private void ImportPeerRsa(string peerPem)
	{
		var rsa = RSA.Create();
		rsa.ImportFromPem(peerPem);
		_peerRsa = rsa;
	}

	private static string ComputeSha256Hex(byte[] bytes)
	{
		var hash = SHA256.HashData(bytes);
		return Convert.ToHexString(hash);
	}

	private static string ReadField(ChatEnvelope envelope, string key)
	{
		if (!envelope.Data.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
		{
			throw new InvalidOperationException($"Missing required field '{key}'.");
		}

		return value;
	}

	private async Task ShutdownAsync()
	{
		_ioCts.Cancel();

		if (_client is not null)
		{
			try
			{
				_client.Close();
			}
			catch
			{
			}
		}

		if (_listener is not null)
		{
			try
			{
				_listener.Stop();
			}
			catch
			{
			}
		}

		await Task.CompletedTask;
	}
}
