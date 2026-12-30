DualView
========

An image manager and viewer. Implements 2 interfaces: GUI an Avalonia
desktop app, and a web app, that both connect to the DualView server.


This is the 3rd version of DualView written in C#.

## Linux installation

With the .NET 10 SDK, GNU Make, and a running systemd user session installed, run
`make install` as your normal user (without sudo). This uses `dotnet publish` to
create self-contained Release executables for Linux x64. The GUI uses ReadyToRun
compilation to improve startup time; the server uses JIT compilation. The GUI is bundled into
`~/bin/DualView.GUI`, and the complete server output (including the web client)
is installed into `~/bin/DualViewServer`.

Installation stops an existing server before replacing files, updates
`dualview-server.service` in `${XDG_CONFIG_HOME:-~/.config}/systemd/user`, reloads
systemd, and enables and starts the service. Application data and configuration
remain in their usual user data directories. Add `~/bin` to your `PATH` to run
`DualView.GUI` by name. Self-contained publishing includes .NET; the applications
still require their native system dependencies.

Available operations:

- `make publish`, `make publish-server`, `make publish-gui`: publish without installing.
- `make install-files`: publish and install files and the service, leaving the server stopped.
- `make install-service`: update just the service definition and reload systemd.
- `make start`, `make stop`, `make restart`: control the server now.
- `make enable`, `make disable`: control automatic startup independently of its current state.
- `make status`: show the server status.

Publish output is stored under `bin/publish`. Build settings can be overridden,
for example `make publish CONFIGURATION=Debug`. `RUNTIME` defaults to `linux-x64`,
matching the current x64 ImageMagick dependency.

The enabled service starts with your systemd user session. To run it at boot
without logging in, enable lingering separately with `loginctl enable-linger "$USER"`
(your system may require administrator authorization). View server output with
`journalctl --user -u dualview-server.service`.

## Automatically show browser imports

Accepted browser plugin image, page, and link requests ask connected desktop clients
to open or activate the importer. To also start the GUI when no client responds,
add an executable path to `server-config.yaml` in the server's data directory:

```yaml
GUILauncher: /home/your-user/bin/DualView.GUI
```

The value is an executable path (or an executable wrapper script), without command
line arguments. The server must run in an environment that can access your desktop
session. On Linux, the GUI starts in a separate group when `/usr/bin/setsid` is
available. Leaving the setting unset disables launching; existing clients still
receive activation requests.

## Using the web app

Open <http://localhost:7362> on the computer running the server. The desktop app and the web app can be used at the same
time. See [DualView.Client/README.md](DualView.Client/README.md) for development.

### Using it from other devices

The server only listens to connections from its own computer by default, and those don't need a login. All other
connections need a password:

1. Open the settings of the web app **on the computer running the server** and set a web login password. Until this is
   done, all requests from other devices are rejected. Changing or removing the password logs out all devices.
2. Make the server available to other devices with a reverse proxy that uses HTTPS. A plain HTTP connection sends the
   password and the images without encryption, so only use one inside a VPN that you trust.

For example, with [Caddy](https://caddyserver.com):

```
dualview.example.com {
    reverse_proxy localhost:7362
}
```

The proxy **must add an `X-Forwarded-For`, `X-Forwarded-Proto`, `Forwarded`, `X-Real-IP` or `Via` header**, as the
server uses them to notice that a request isn't really from its own computer. Without them **everyone who can connect to
the proxy has access without a password**. Caddy adds them by default, but nginx needs to be configured to do it:

```
location / {
    proxy_pass http://localhost:7362;
    proxy_http_version 1.1;
    proxy_set_header Host $http_host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection "upgrade";
    client_max_body_size 50m;
}
```

The proxy also needs to keep the original `Host` header (or add `X-Forwarded-Host`), as requests sent by other websites
are rejected by comparing it to the address of the website. Prefer a proxy that sets `X-Forwarded-For`, `X-Real-IP` or
`Forwarded` to the address of the browser: login attempts are limited separately for each address. With only the other
headers clients can make up their address, which leaves just the limit of 100 attempts per minute for everyone together.

Check that the login works by opening the address in a private window: it has to ask for the password.

If the proxy can't add these headers, require a login from everyone in `server-config.yaml`:

```yaml
AlwaysRequireLogin: true
```

The desktop app can't connect while this is on, as it doesn't support the login. The password also can't be changed, so
set it before turning this on. As the proxy is expected to not add any headers, everyone behind it shares the same limit
of 10 login attempts per minute.

To connect without a proxy, for example through a VPN, set the address that the server listens to in the same file. Don't
open this port to the internet.

```yaml
ListenUrl: http://0.0.0.0:7362
```

If the password is forgotten, set a new one on the computer running the server.

Only `localhost` and loopback addresses like `127.0.0.1` work without a login on the computer running the server. Other
names for the same computer need the password.

A login is valid for 180 days after it was last used. Logging out only removes the login from that browser, it doesn't
invalidate copies of the cookie. If a device is lost or a login may have been copied, change the password, which logs out
all devices.
