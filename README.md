# <img src="site/assets/icon.svg" alt="" width="40"> Pennywise

Website: <https://droosma.github.io/pennywise/>

A self-hosted budget app for a household. It shows what is in the pot: which part of the money in your bills account is for which bill, what is reserved for emergencies, and what has no purpose yet.

Your data stays on your own machine, in files that you can open without the app.

Status: just started, there is nothing to use yet. See [DESIGN.md](DESIGN.md).

## Start

Needs the .NET SDK from `global.json`.

```bash
dotnet run --project src/Pennywise.Host
```

Open <http://localhost:5090>. To get in, first register an app at Microsoft and add your account: see [docs/sign-in.md](docs/sign-in.md).

## Settings

Set these as environment variables before you start Pennywise.

| Environment variable | What it does |
|---|---|
| `Data__Folder` | The folder for the data. See [Data folder](#data-folder) |
| `Auth__Microsoft__ClientId` | The client ID of the app at Microsoft |
| `Auth__Microsoft__ClientSecret` | The client secret of that app. Never put it in a file in this repository |
| `Auth__AllowedUsers__0` | The first account that gets in. Only fills an empty list |
| `Auth__FakeLogin__Enabled` | A fake sign-in, only for development |

[docs/sign-in.md](docs/sign-in.md) explains the `Auth` settings.

## Start sheet

An empty budget can be filled once from an Excel file, on the page `/budget/start`. Download the empty sheet there, or look at the made-up example `samples/start.xlsx`. Pennywise shows all rows and totals first, and saves nothing until all rows are right and you confirm. It reads the sheets `Budget` and `Inkomen` and keeps no copy of the file.

## Data folder

Without `Data__Folder`, the data folder is `pennywise` in your local application data folder. On Linux this is usually `~/.local/share/pennywise`, on Windows `%LOCALAPPDATA%\pennywise`.

| In the data folder | What it holds |
|---|---|
| `pennywise.db` | The data, in one SQLite file. While Pennywise runs, `pennywise.db-wal` and `pennywise.db-shm` can be next to it |
| `copies` | Copies of the database |
| `keys` | The keys that protect the sign-in cookie |

On Linux and macOS, Pennywise closes the data folder to other users of the machine (rights 0700), also when the folder exists. Give Pennywise a folder of its own. If Pennywise cannot close the folder, the log shows a warning.

## Copies

Pennywise makes these copies in the folder `copies`:

| File name | When | Kept |
|---|---|---|
| `<date>-daily.db` | One each day that Pennywise runs | The last 14 |
| `<date>-before-<number>.db` | Before an update changes an existing database. `<number>` is the first new migration | The last 5 |

If a daily copy fails, the start page says `De kopie is niet gelukt`. If the copy before an update fails, Pennywise does not start and does not change the database.

The copies are on the same machine, so they do not replace a backup.

### Put a copy back

1. Stop Pennywise.
2. Move `pennywise.db` out of the data folder. Move `pennywise.db-wal` and `pennywise.db-shm` with it, if they are there.
3. Copy the file from `copies` to the data folder and give it the name `pennywise.db`.
4. Start Pennywise. If you use a copy from before an update, start the old version, or Pennywise updates the database again.

## Develop

```bash
git config core.hooksPath .githooks   # refuses commits with personal data
dotnet build Pennywise.slnx -warnaserror
dotnet test Pennywise.slnx
```

To run the app without Microsoft, see [Sign-in without Microsoft](docs/sign-in.md#sign-in-without-microsoft-for-development).

Free software under the [MIT license](LICENSE).
