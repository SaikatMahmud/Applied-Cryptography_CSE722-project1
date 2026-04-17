using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

internal sealed partial class ChatApp
{
	private async Task HandleListenAsync(string args)
	{
		if (!int.TryParse(args, out var port))
		{
			throw new InvalidOperationException("Usage: listen <port>");
		}

		if (_listener is not null)
		{
			throw new InvalidOperationException("Listener already running.");
		}

		_listener = new TcpListener(IPAddress.Any, port);
		_listener.Start();
		Console.WriteLine($"[net] Listening on 0.0.0.0:{port} ...");

		_ = Task.Run(async () =>
		{
			try
			{
				var accepted = await _listener.AcceptTcpClientAsync(_ioCts.Token);
				if (_client is null)
				{
					await AttachClientAsync(accepted, "incoming");
					Console.WriteLine("[net] Peer connected.");
				}
				else
				{
					accepted.Close();
					Console.WriteLine("[net] Ignored extra incoming connection.");
				}
			}
			catch (OperationCanceledException)
			{
			}
			catch (Exception ex)
			{
				Console.WriteLine($"[net] Listener error: {ex.Message}");
			}
		});
	}

	private async Task HandleConnectAsync(string args)
	{
		var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		if (parts.Length != 2 || !int.TryParse(parts[1], out var port))
		{
			throw new InvalidOperationException("Usage: connect <ip> <port>");
		}

		if (_client is not null)
		{
			throw new InvalidOperationException("Already connected. Restart app for a fresh session.");
		}

		var client = new TcpClient();
		await client.ConnectAsync(IPAddress.Parse(parts[0]), port, _ioCts.Token);
		await AttachClientAsync(client, "outgoing");
		Console.WriteLine($"[net] Connected to {parts[0]}:{port}");
	}

	private async Task AttachClientAsync(TcpClient client, string direction)
	{
		_client = client;
		var stream = client.GetStream();
		_reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
		_writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

		_ = Task.Run(() => ReceiveLoopAsync(_ioCts.Token));
		await SendEnvelopeAsync(new ChatEnvelope
		{
			Type = MessageType.System,
			SenderId = _nodeId,
			TimestampUtc = DateTimeOffset.UtcNow,
			Data = new Dictionary<string, string>
			{
				["message"] = $"{_nodeId} connected via {direction} channel"
			}
		});
	}

	private async Task ReceiveLoopAsync(CancellationToken ct)
	{
		while (!ct.IsCancellationRequested && _reader is not null)
		{
			string? line;
			try
			{
				line = await _reader.ReadLineAsync(ct);
			}
			catch (OperationCanceledException)
			{
				break;
			}
			catch (Exception ex)
			{
				Console.WriteLine($"[net] Receive error: {ex.Message}");
				break;
			}

			if (line is null)
			{
				Console.WriteLine("[net] Peer disconnected.");
				break;
			}

			ChatEnvelope? envelope;
			try
			{
				envelope = JsonSerializer.Deserialize<ChatEnvelope>(line, _jsonOptions);
			}
			catch
			{
				Console.WriteLine("[proto] Ignored malformed message.");
				continue;
			}

			if (envelope is null)
			{
				continue;
			}

			await HandleIncomingEnvelopeAsync(envelope);
		}
	}

	private async Task SendEnvelopeAsync(ChatEnvelope envelope)
	{
		EnsureConnected();
		var json = JsonSerializer.Serialize(envelope, _jsonOptions);
		lock (_sendLock)
		{
			_writer!.WriteLine(json);
		}
		await Task.CompletedTask;
	}
}
