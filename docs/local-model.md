# Local model

Pennywise can connect to a model that runs in your own house, on a server with an OpenAI-compatible interface. Set `Model__Url` to its base address, for example `http://127.0.0.1:8080/v1`, and set `Model__Name`. Without `Model__Url` there is no model. Pennywise does not ask the model anything yet.

Pennywise connects only to these addresses: `127.0.0.0/8`, `::1`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `100.64.0.0/10` (Tailscale), `fc00::/7` and `fe80::/10`. It checks each new connection, so a name that later points to the internet is refused too. It uses no proxy, follows no redirect and downloads no certificates. When a setting is wrong or the address is on the internet, Pennywise starts without a model and writes an error to its log.
