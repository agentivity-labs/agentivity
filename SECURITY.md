# Security

## Report a vulnerability

Please report security problems **privately**, not in a public issue.

Write to **hello@agentivity.io** and include:

- what you found and where
- the steps to reproduce it
- the version or commit you tested

We will read your report and tell you what we plan to do.

## A known limit

The engine has **no built-in login** yet. Anyone who can reach the server can use it, including the stored AI credentials and the
steps that run code. **Never expose it to the internet.** Run it only on a network you trust or behind your own access controls.

Because there is no login, a web page you visit must not be able to use it either. So, by default:

- It listens on `127.0.0.1` only when run from source. The Docker image listens inside its container: publish its port
  on `127.0.0.1` (`-p 127.0.0.1:5005:5005`), as the README does.
- It answers only the pages it serves itself (the Studio). A browser request from any other origin is refused (403).
  To let an app of yours on another address call it (a VibeApp on its own domain, a sample on another port), list its
  origin in `Cors:AllowedOrigins` (`Cors__AllowedOrigins__0=https://app.example.com`). `*` lets every site in again and
  is logged as a warning.
- It answers only the names `localhost`, `127.0.0.1` and `[::1]`, so that a site that points its own name at your
  machine (DNS rebinding) is refused. To reach it by another name, list that name in `Cors:AllowedHosts`
  (`Cors__AllowedHosts__0=agentivity.lan`).

The missing login itself is a known limit. Anything beyond it is welcome as a report, for example a way around your own access
controls, a way out of a code step, or a way to read data you should not reach.

## Supported versions

Agentivity is **pre-release**. Only the latest commit is supported.
