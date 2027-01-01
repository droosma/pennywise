# <img src="site/assets/icon.svg" alt="" width="40"> Pennywise

Website: <https://droosma.github.io/pennywise/>

A self-hosted budget app for a household. It shows what is in the pot: which part of the money in your bills account is for which bill, what is reserved for emergencies, and what has no purpose yet.

Your data stays on your own machine, in files that you can open without the app.

## What it does now

Pennywise is in development. See [DESIGN.md](DESIGN.md) for the plan.

The start page shows the bills account as a pot: the balance, counted from one that you type, the bills that are coming, what is reserved for emergencies, the buffer and what has no purpose yet. It also looks 12 months ahead and warns when the coming year does not fit, and it says what can make a number wrong. [docs/pot.md](docs/pot.md) explains it.

<img src="site/assets/pot.png" alt="The start page of Pennywise on a phone, with made-up data: a balance of € 4.000, bills of € 1.415, reserves of € 955, a buffer of € 250 and € 1.380 with no purpose yet" width="320">

For the budget, you can:

- keep a joint budget and a budget for each person, and see each share of the joint costs by income;
- see what each person deposits this month and next month, and why it changes: a full reserve does not count;
- see for each month what each person should deposit and what came in, and when a standing order has to change;
- fill an empty budget once from an Excel file;
- change amounts from a date, and see the budget of any date;
- calculate the amount for power and gas, water or a car from prices and usage;
- type meter readings and see what the year will cost;
- see every change, with who made it and when;
- go on without the app, with an Excel file that follows every change.

[docs/budget.md](docs/budget.md) explains these.

For your payments, you can:

- import the CSV file of a Knab or ING payment account, or of an ING credit card, and see what happened to each row;
- have transfers between own accounts recognised;
- answer once for payments that look alike, and make a rule from the answer;
- split one payment over more budget lines, to the cent;
- find payments and correct where they belong;
- connect a model in your own house that proposes where the open payments belong. You say yes or no.

[docs/import.md](docs/import.md) explains these. [docs/model.md](docs/model.md) explains the model: how to connect it, what it gets and how to measure it.

For a “what if”, such as a lost job, you can keep scenarios with other incomes, one-off amounts and savings, and say for each budget line whether it stays, can be cheaper or can go. A scenario never changes the budget. Its result says until when the savings last and which cuts help most. [docs/scenarios.md](docs/scenarios.md) explains these.

## Start

Needs the .NET SDK from `global.json`.

To use Pennywise with your own data:

```bash
dotnet run -c Release --no-launch-profile --project src/Pennywise.Host -- --urls http://localhost:5090
```

Open <http://localhost:5090>. To get in, first register an app at Microsoft and add your account: see [docs/sign-in.md](docs/sign-in.md).

## Settings

Set these as environment variables before you start Pennywise.

| Environment variable | What it does |
|---|---|
| `Data__Folder` | The folder for the data. See [Data folder](#data-folder) |
| `Excel__Folder` | The folder for the Excel file. Without it, the data folder. See [The Excel file](docs/budget.md#the-excel-file) |
| `Model__Url` | The address of a model in your own network. See [Local model](docs/model.md) |
| `Model__Name` | The name of the model at that address |
| `Model__Key` | The key of that server, if it asks for one. Never put it in a file in this repository |
| `Model__Think` | `false` lets the model answer without thinking first. Without it, `true` |
| `Model__Limit` | From which chance, 0 to 100, a proposal is in the list to answer with yes or no. Without it, `80` |
| `Auth__Microsoft__ClientId` | The client ID of the app at Microsoft |
| `Auth__Microsoft__ClientSecret` | The client secret of that app. Never put it in a file in this repository |
| `Auth__AllowedUsers__0` | The first account that gets in. Only fills an empty list |
| `Auth__FakeLogin__Enabled` | A fake sign-in, only for development |

[docs/sign-in.md](docs/sign-in.md) explains the `Auth` settings.

A plain `dotnet run --project src/Pennywise.Host` starts in the Development environment. See [Development and your data](#development-and-your-data).

## Data folder

Without `Data__Folder`, the data folder is `pennywise` in your local application data folder. On Linux this is usually `~/.local/share/pennywise`, on Windows `%LOCALAPPDATA%\pennywise`.

| In the data folder | What it holds |
|---|---|
| `pennywise.db` | The data, in one SQLite file. While Pennywise runs, `pennywise.db-wal` and `pennywise.db-shm` can be next to it |
| `copies` | Copies of the database |
| `keys` | The keys that protect the sign-in cookie |
| `Pennywise.xlsx` | The [Excel file](docs/budget.md#the-excel-file), unless `Excel__Folder` is set |

On Linux and macOS, Pennywise closes the data folder to other users of the machine (rights 0700), also when the folder exists. Give Pennywise a folder of its own. If Pennywise cannot close the folder, the log shows a warning.

### Development and your data

A start in the Development environment never opens your real data:

- Without `Data__Folder`, each start makes a new temporary folder, `pennywise-dev-<random>`. The log names it. Pennywise removes it when it stops.
- The temporary folders of a run are below `pennywise-run-<user>-<process>-<random>` in the temporary folder of the system. A later start removes the folders of runs that ended without doing that. When you set `Data__Folder` or `Excel__Folder` to a place in the folder of an earlier run, Pennywise puts the file `chosen-by-a-setting` in that folder and never removes it. Delete it yourself. On macOS and Windows, Pennywise cannot see if a process still uses a folder, so a later start removes nothing there.
- With `Data__Folder` set to the default folder above, Pennywise does not start.
- The database keeps which kind of build made it. In Development, Pennywise does not start on a database of a release build, or of a version that did not keep this yet. A release build that uses a development database makes it a release database.

## Copies

Pennywise makes these copies in the folder `copies`:

| File name | When | Kept |
|---|---|---|
| `<date>-daily.db` | One each day that Pennywise runs | The last 14 |
| `<date>-before-<number>.db` | Before an update changes an existing database. `<number>` is the first new migration | The last 5 |

If a daily copy fails, the start page says `The copy did not work`. If the copy before an update fails, Pennywise does not start and does not change the database.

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
