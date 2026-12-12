# Changelog

All notable changes to the public repository are listed here.

## Unreleased

- Pre-release. No version has been published yet.
- Without sign-in (Community), the API now answers only the web pages it serves itself (the Studio). A page of another
  origin (a VibeApp on its own domain, a sample on another port) is refused with 403 until its origin is listed in
  `Cors:AllowedOrigins` (`-e Cors__AllowedOrigins__0=https://app.example.com`). It also answers only the names
  `localhost`, `127.0.0.1` and `[::1]` (against DNS rebinding): to reach it by another name (another machine, a tunnel
  for webhooks), list that name in `Cors:AllowedHosts`. Run from source, it listens on `127.0.0.1` only; the Docker image
  still listens on every address of its container.
- Cancelling, pausing or taking up an execution whose runs have all ended now answers 409 with its state, instead of
  marking it cancelled, paused or active for ever.
- Folders are supported by the basic workspace storage, like every other storage. Only versioning stays out of it.
- The storage "mode" setting (`WorkspaceStorage:Mode`) is gone: the storage module that is loaded decides what the workspace offers.
