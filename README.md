# Pennywise

A self-hosted budget app for a household. It answers one question first: how much of the money in your bills account must stay there, and how much can you spend?

Your data stays on your own machine, in files that you can open without the app.

Status: just started, there is nothing to use yet. See [DESIGN.md](DESIGN.md).

## Develop

Needs the .NET SDK from `global.json`.

```bash
git config core.hooksPath .githooks   # refuses commits with personal data
dotnet test Pennywise.slnx
dotnet run --project src/Pennywise.Host
```

Free software under the [MIT license](LICENSE).
