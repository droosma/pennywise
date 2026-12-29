# <img src="site/assets/icon.svg" alt="" width="40"> Pennywise

Website: <https://droosma.github.io/pennywise/>

A self-hosted budget app for a household. It shows what is in the pot: which part of the money in your bills account is for which bill, what is reserved for emergencies, and what has no purpose yet.

Your data stays on your own machine, in files that you can open without the app.

Status: just started, there is nothing to use yet. See [DESIGN.md](DESIGN.md).

## Develop

Needs the .NET SDK from `global.json`.

```bash
git config core.hooksPath .githooks   # refuses commits with personal data
dotnet test Pennywise.slnx
dotnet run --project src/Pennywise.Host
```

The data is in one SQLite file, `pennywise.db`, in the data folder. The setting `Data:Folder` names that folder (environment variable `Data__Folder`). Without it, the folder is `pennywise` in your local application data folder.

Free software under the [MIT license](LICENSE).
