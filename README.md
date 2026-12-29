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

## Sign-in

Only Microsoft accounts on a list get in.

1. Register an app in Microsoft Entra for accounts in any organisation and personal Microsoft accounts. Add the web redirect URI `http://localhost:5090/signin-oidc` and make a client secret.
2. Set `Auth__Microsoft__ClientId` and `Auth__Microsoft__ClientSecret` as environment variables. Never put the secret in a file in this repository.
3. Start Pennywise and sign in. The page `Geen toegang` shows the id of your account, `aad:<tenant id>:<object id>`.
4. Set `Auth__AllowedUsers__0` to that id and start Pennywise again. For one account, `Auth__AllowedUsers` with that id works too.

`Auth:AllowedUsers` only fills an empty list. After that, the list is the table `app_user` in the database. When an account that is not on the list signs in, the log shows a warning with its id.

For development without Microsoft, set `Auth__FakeLogin__Enabled=true`. This works only in a Debug build in the Development environment. Pennywise does not start with it anywhere else. The fake account is `aad:00000000-0000-0000-0000-000000000000:00000000-0000-0000-0000-000000000001`.

## Data

The data is in one SQLite file, `pennywise.db`, in the data folder. The setting `Data:Folder` names that folder (environment variable `Data__Folder`). Without it, the folder is `pennywise` in your local application data folder.

On Linux and macOS, Pennywise closes the data folder to other users of the machine (rights 0700), also when the folder exists. Give Pennywise a folder of its own. If Pennywise cannot close the folder, the log shows a warning.

Pennywise keeps copies of the database in the folder `copies` inside the data folder: the last 14 daily copies and the last 5 copies from before an update. They are on the same machine, so they do not replace a backup.

To go back to a copy:

1. Stop Pennywise.
2. Delete `pennywise.db-wal` and `pennywise.db-shm` from the data folder, if they are there.
3. Put the copy in the data folder with the name `pennywise.db`.
4. Start Pennywise. After a copy from before an update, start the old version, or Pennywise updates the database again.

Free software under the [MIT license](LICENSE).
