# Security Policy

Nexus Unity is a local Unity Editor automation package. It intentionally exposes powerful editor operations, including file writes, asset changes, play mode control, reflection-based inspection (private members included), and code compilation. Treat the server as a trusted local developer tool, not as a network service.

## Supported Versions

| Version | Supported |
|---|---|
| `1.8.x` | Yes |
| `1.7.x` | Yes |
| `1.6.x` | Yes |
| `1.5.x` | Yes |
| Older than 1.5 | No |
| Pre-public `2.x` / `3.x` internal builds | No |

## Security Model

- The server binds only to loopback addresses (`127.0.0.1` / `localhost`).
- HTTP and WebSocket requests are rejected unless the request URL is loopback.
- Every method except `get_server_status` needs the per-project auth token. A request without it gets HTTP 401 before anything runs.
- Browser `Origin` headers, when present, must also be loopback `http` or `https` origins.
- File APIs resolve paths and enforce the Unity project root boundary.
- The auth token is stored in `Library/NexusUnityAuthToken.txt` of the Unity project. On macOS and Linux only the user who runs Unity can read it (mode `0600`); on Windows it has the access rights of its folder.
- HTTP and WebSocket payloads are capped to reduce memory exhaustion risk.
- No remote authentication layer is provided. Do not proxy or expose the server to a LAN, VPN, container bridge, tunnel, or public internet endpoint.

## Trust Model

- The auth token keeps out programs and web pages that do not have it. It does not limit a program that has it.
- **By design, a caller with the token can run any menu command and call the methods of a GameObject or component, private ones included, because it can also write and compile C# code in the project.** A list of allowed methods or menu items would not add protection.
- Compiled code runs with your user rights. The project-root check of the file methods and `confirm: true` protect against mistakes; they are not a security boundary.
- Any program that runs as your user can read the token file. Client configs written by `Auto Setup` contain the token too: do not commit or share them.
- Connect only agents and tools that you trust with the whole project.

## Reporting a Vulnerability

Please report suspected vulnerabilities privately through GitHub Security Advisories for the public repository:

```text
https://github.com/ForkHorizon/NexusUnity/security/advisories/new
```

Include:

- Affected Nexus Unity version and Unity version.
- Operating system.
- Reproduction steps or proof-of-concept payload.
- Expected impact.
- Whether the server was exposed beyond loopback.

Do not include secrets, tokens, private project source, or proprietary assets in the report. Use `[REDACTED]` for sensitive values.

## Disclosure Target

We aim to acknowledge valid reports within 7 days and publish a fix or mitigation guidance before public disclosure whenever practical.
