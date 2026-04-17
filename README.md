## 1. Requirements

- Windows, Linux, or macOS
- .NET 8 SDK installed
- Two terminals (or two machines in same network)

## 2. Build

From workspace root:

```powershell
dotnet build .\EncryptedChat\EncryptedChat.csproj
```

## 3. Run

Open two terminals from the workspace root.

Terminal A (listener) [use any free port, e.g., 9000]:

```powershell
dotnet run --project .\EncryptedChat\EncryptedChat.csproj
listen 9000
```

Terminal B (connector):

```powershell
dotnet run --project .\EncryptedChat\EncryptedChat.csproj
connect 127.0.0.1 9000
```

You can also run on two machines by replacing `127.0.0.1` with the listener machine IP.

## 4. Commands

Inside the app, supported commands are:

- `help`
- `listen <port>`
- `connect <ip> <port>`
- `send <message>`
- `keyx`
- `sessionkey`
- `esend <message>`
- `status`
- `exit`

## 5. Demo Sequence

1. Connect two clients.
2. Send plaintext messages using `send` from both sides.
3. Start public key exchange from one side with `keyx`.
4. Start shared secret exchange from one side with `sessionkey`.
5. Send encrypted messages using `esend` from both sides.
