# Pennywise: agent rules

Read `DESIGN.md` before you change code.

## Personal data

This repo is public and the app is about somebody's money.

- Never read, copy or name anything from `~/pennywise-private`. It holds real bank statements. Only the owner uses it.
- Use made-up people, amounts and accounts in code, tests, samples, screenshots, issues, commit messages and pull requests. Test account numbers use the bank code `TEST`, for example `NL00TEST0123456789`.
- The owner runs a real Pennywise on this machine, on port 5090, with his own money in it. **Always start the app with your own data folder and your own port**, for example `Data__Folder=<your temporary folder>/data ASPNETCORE_URLS=http://localhost:5190 dotnet run ...`. Never use port 5090. Never open `~/.local/share/pennywise*`. Stop only a process that you started, by its process id: never `pkill dotnet` or everything on a port. (A worker did this wrong on 2026-12-30: it updated the owner's database with an unfinished version and stopped his app.)
- A task makes one temporary folder with `mktemp -d`, puts everything in it (data, pictures, logs, scripts of your own), and removes it and stops its own processes before it finishes, also when you give up. Pictures go to the pull request, not to a folder.
- `scripts/check-private.sh` refuses data files outside `samples/`, real account numbers and a private word list. Never work around it. If it refuses something that is harmless, change the text.

## Rules

- `DESIGN.md` marks each topic as Decided, Proposed or Open. Do not build on an Open topic. Ask the owner.
- No network calls with financial data, no telemetry, no cloud AI. The only exception is the local model of `DESIGN.md`, at an address that the app checks to be private. A download of public data (price indexes) sends nothing about the user.
- `site/privacystatement.html` is a promise. A change that stores or sends something new changes that page in the same pull request.
- Money is `decimal`, never `double`. Round only when showing an amount.
- A page follows `docs/design/README.md`. Look at the example pages there before you build one, and use the classes of `docs/design/theme.css`. Compare your screenshot with them before you finish.
- A change of a page runs `scripts/look.sh`. For a task, give it a folder in your temporary folder: `scripts/look.sh <folder>/look`. Look at the pictures of that page, dark and light, at 1280 and 390 px, beside its example in `docs/design`, and put them in the pull request. The reviewer looks at them too: a page that breaks a rule of `docs/design/README.md` does not pass.
- A new page is added to `tools/Pennywise.Demo/Pages.cs`. A page that breaks a rule of the page test is repaired, not added to the list of broken pages in `HouseholdPagesTests`: that list only gets shorter.
- Every number on a screen can be opened to the transactions or budget lines behind it.
- Nothing disappears silently: an import accounts for every row, and a total shows the part that it cannot explain.
- The business logic is in `src/Pennywise.Core` and does no I/O. It gets the date passed in and never reads the clock.
- A test or a tool makes a temporary folder with `TemporaryFolders.Create`, never with `Directory.CreateTempSubdirectory`. A script removes its folder and stops its processes in a `trap` for `EXIT`, `INT` and `TERM`.
- Each new way to fail gets a test that shows what the person sees.
- Screens are in English for now (owner, 2026-12-30), and every page works at a width of 390 px. Many issues still give labels in Dutch: use a plain English text with the same meaning. Keep amounts as `€ 1.234,50` and existing addresses such as `/budget/regel`. Write dates as `24 February 2026`. Words that the user reads in a file stay as they are in that file, such as the columns of the start sheet and of Knab.
- When you change a page that still has Dutch text, translate the text that you touch.
- Tasks that add a migration take the next free number in `src/Pennywise.Data/Migrations` and renumber after a rebase if needed.
- LF line endings. No secrets in files. Conventional Commits.
- Rebase your branch onto main. Never merge main into it.
