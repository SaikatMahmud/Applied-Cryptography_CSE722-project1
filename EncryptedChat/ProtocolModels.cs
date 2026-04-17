internal sealed class ChatEnvelope
{
	public MessageType Type { get; set; }
	public string SenderId { get; set; } = string.Empty;
	public DateTimeOffset TimestampUtc { get; set; }
	public Dictionary<string, string> Data { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class SessionKeyPackage
{
	public string SessionId { get; set; } = string.Empty;
	public string KeyBase64 { get; set; } = string.Empty;
	public string CreatedAtUtc { get; set; } = string.Empty;
}

internal enum MessageType
{
	System,
	PlainText,
	PublicKeyInit,
	PublicKeyResponse,
	SessionKeyExchange,
	EncryptedChat
}
