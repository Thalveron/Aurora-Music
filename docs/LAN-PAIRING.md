# LAN account pairing

Aurora can copy selected music-server accounts from a signed-in client to a pending client
on the same LAN. There is no Aurora relay, public backend, cloud account or third-party
account system in this flow.

The Windows client is the reference implementation. Android, Android TV, iOS and macOS
must implement the same wire protocol when those clients are added.

## User flow

1. The pending device opens **Receive authorization**. It shows a QR code and a six-digit
   pairing code.
2. The signed-in device opens **Authorize a device**. It either discovers the pending device
   through UDP or reads/pastes the QR content.
3. The signed-in device selects one or more server accounts, enters the six-digit code if it
   did not come from the QR, and confirms.
4. The pending device shows the source device, the account labels and a six-digit security
   code. The user must explicitly allow or deny.
5. After allow, only the selected encrypted credentials are sent. The pending device tests
   each login, stores valid credentials in its platform secure store, adds the accounts and
   starts loading the libraries.

Denial, expiry, five failed code attempts or a completed transfer ends the session. Manual
login remains available everywhere.

## Security properties

- X25519 ephemeral key exchange.
- HKDF-SHA256 key derivation bound to the session id, both ephemeral public keys and the
  one-time six-digit code.
- AES-256-GCM for every encrypted frame, with the session id as associated data.
- The QR contains only the ephemeral session public key and the one-time code. It never
  contains a password, API token, server cookie or long-lived account token.
- The UDP advertisement contains the session id, endpoint, ephemeral public key, device name
  and expiry. It does not contain the pairing code or any account data.
- The pending device must approve the request before the source sends a single credential.
- The source must select accounts and confirm on its own screen. Both sides display the same
  six-digit security code (SAS); a mismatch means an active LAN attacker and must be denied.
- The code expires after five minutes, is one-time and is invalidated after five failed
  authentication attempts.
- TCP accepts only loopback/site-local addresses. The listener binds to the LAN address, not
  to `0.0.0.0`. There is no public relay or internet fallback.
- Credentials are encrypted in memory until transferred, then stored through the platform
  secure store (Windows DPAPI today).

## Wire protocol

Transport: TCP, one connection per session. Frames are a 4-byte big-endian length followed by
UTF-8 JSON. Encrypted frames are JSON strings containing a Base64URL nonce+ciphertext.

```text
Pending (host)                         Signed-in (client)
  UDP beacon  --------------------->  discovery
  TCP listen  <---------------------  connect
                                      Hello {version,session,source,publicKey}
                                      Encrypted Auth
               Encrypted Ready {target,sas}
                                      Encrypted Request {accounts metadata}
               [local user approval]
               Encrypted Decision {approved}
                                      Encrypted Transfer {accounts + secrets}
               Encrypted Result {imported,skipped,failed}
```

The QR URI is:

```text
aurora://pair?version=1&session=...&host=192.168.1.20&port=...&key=...&code=123456
```

Discovery uses UDP port `47831` with a JSON beacon. TCP uses an ephemeral port advertised in
the beacon/QR.

## Account credential mapping

| Protocol | Credential sent | Notes |
|---|---|---|
| Subsonic/Navidrome | password | Subsonic has no portable per-device token API; encrypted transfer is required. |
| Jellyfin/Emby | access token | The token is already a device access token. |
| Plex | access token | The token is already a device access token. |

The protocol has a `credential` discriminator (`password` or `token`) so a future server
adapter can issue an independent device token without changing the pairing messages. The
current Jellyfin/Plex adapters reuse the existing access token; they do not create a second
server-side token when the server does not expose a delegation API.

## Platform implementation requirements

Each client must provide:

- X25519, HKDF-SHA256 and AES-256-GCM (or a reviewed equivalent binding to the same protocol).
- UDP discovery on port 47831 and direct TCP on the LAN.
- A camera QR scanner on mobile/TV where available; Windows can paste the QR URI.
- Platform secure storage: Windows DPAPI, macOS Keychain, iOS Keychain, Android Keystore.
- Local-network permission prompts: iOS `NSLocalNetworkUsageDescription` and Bonjour service
  declaration; Android `INTERNET` and network-state permissions. Android TV follows Android.
- The same account import rule: validate the login before writing the credential; never add an
  invalid account silently.
- No analytics, cloud relay or account backend in this flow.

## Current scope

Implemented in the Windows reference client:

- protocol, crypto, discovery, QR generation, code entry/paste, account selection, target
  approval, encrypted transfer, credential validation, account persistence and library scan.

Not implemented because those clients do not exist in this repository yet:

- camera scanning on iOS/Android/TV;
- platform secure storage adapters for macOS/iOS/Android;
- mDNS on Apple platforms (UDP discovery is the baseline; mDNS can be added later).
