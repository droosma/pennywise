# Budget

This page is about the budget and income in Pennywise, their history, and the Excel file that follows them. The screens are in Dutch, so this page gives the Dutch words.

There is one joint budget (`Gezamenlijk`) and one for each person. A budget has groups, a group has lines, and a line can have parts, for example the interest and the repayment of a mortgage.

The menu item `Budget` (`/budget`) shows one budget with the totals per month and per year. Select a group to see its lines, and select a line to change it. Under the budget, `Inkomen en aandeel` shows the income of each person and their share of the joint costs. The share follows the income.

To fill an empty budget, use the [start sheet](#start-sheet) or add the lines yourself with `Regel toevoegen` and `Inkomen invoeren`.

## Lines

### Kinds

Each line has a kind (`Soort`).

| On the line form | In the Excel files | Meaning |
|---|---|---|
| `Rekening` | `Rekening` | A bill that will come |
| `Reserve` | `Reservering` | Money for something that may not happen |
| `Sparen` | `Sparen` | Money for a goal |
| `Teruggave` | `Teruggave` | Money that comes back. It makes the totals lower |

### Rhythms

The rhythm says how often the amount comes: each N weeks, months or years. You type the number in `Elke` and select the period. On the line form, the number is at most 600 weeks or months, or 50 years.

| Rhythm | Per year |
|---|---|
| Each N months | amount × 12 ÷ N |
| Each N years | amount ÷ N |
| Each N weeks | amount × 365.25 ÷ (7 × N) |

The amount per month is the amount per year ÷ 12. Pennywise rounds only what it shows. When the rounded rows do not add up to the rounded total, a row `Afrondingsverschil` shows the difference.

## Start dates and changes

A new amount does not replace the old one. It has a date from which it counts (`Geldt vanaf`). The form proposes the first day of the next month, or the start of the line when that is later.

| You want to | Do this |
|---|---|
| Add a line | `Regel toevoegen`. The line counts from its date. Before that date it is not in the budget |
| Change an amount or a rhythm | Select the line, type the new values and the date. The old values count until that date |
| Correct a wrong amount | Save the right amount with the same date |
| Stop a line | Select the line and use `Stoppen vanaf`. The line counts until that date. A line that stops on its start date never counts |
| Change the group, name or part | Select the line and type the new name. The new name also shows on earlier dates |
| Change the income | `Inkomen wijzigen`. Type the income per month of one person and the date |

The kind of a line and whose it is (`Van`) cannot change. Stop the line and add a new one.

A new amount must start before the stop date of its line. A later amount that you saved before stays, and counts from its own date.

After you save a new line, a new amount, a stop date or an income, the page shows the period that changes and the difference per month and per year.

To see the budget of another day, select a date on the budget page and then `Toon`. The amounts are of that date, and the names are those of now.

## History

`Alle wijzigingen` (`/budget/geschiedenis`) shows each change of the budget and the income, the newest first, 50 on a page. A change shows who made it, when, the old and new amount, the date from which it counts, the difference per year and the note (`Notitie`). A new name or a moved stop date shows words and no amounts.

For one line, select the line and then `Bedragen en verschil per jaar van deze regel`. Nothing in the app changes or removes the history.

## Start sheet

An empty budget can be filled once from an Excel file (`.xlsx`, at most 5 MB) on the page `/budget/start`. Empty means that there is no line and no income. Download the empty sheet there, or look at the made-up example [`samples/start.xlsx`](../samples/start.xlsx).

The file has two sheets. The first row of each sheet holds the column names, in the order of these tables. Leave the cells to the right of the columns empty.

Sheet `Budget`, one row for each line or part:

| Column | What to put in it |
|---|---|
| `Van` | `Gezamenlijk` or the name of a person |
| `Groep` | The group |
| `Regel` | The name of the line |
| `Onderdeel` | The part of the line. It can be empty |
| `Soort` | `Rekening`, `Reservering`, `Sparen` or `Teruggave` |
| `Bedrag` | A number of 0 or more, with at most two decimals |
| `Elke` | A whole number from 1 to 999. Empty means 1 |
| `Eenheid` | `maand`, `jaar` or `week` |

Sheet `Inkomen`, one row for each person:

| Column | What to put in it |
|---|---|
| `Van` | The name of a person |
| `Bedrag` | The income per month |

Each sheet holds at most 2000 rows, and a text at most 100 characters. `Van`, `Groep`, `Regel` and `Onderdeel` together must be different on each row.

`Controleren` shows the rows and totals, and saves nothing. When a row is wrong, the page names the sheet and the row. When all rows are right, `Opslaan als startbudget` saves them. These amounts have no start date: they count from the beginning. Pennywise keeps no copy of the file.

## The Excel file

Pennywise writes `Pennywise.xlsx` again after every change of the budget or the income, so that you can go on if Pennywise ever stops. It never reads the file, and it overwrites what you change in it.

The file is in the [data folder](../README.md#data-folder), or in the folder of the setting `Excel__Folder`. It holds your budget and income. If you put it in a synced folder, the sync service gets it. It does not hold your payments.

| Sheet | What it holds |
|---|---|
| `Budget` | The budget of the date in `Stand op`, one row for each line or part, with formulas for per month, per year, the totals and the shares. Below them, what changes later |
| `Inkomen` | The income of each person on that date |
| `Geschiedenis` | Every change, the newest first |

Pennywise writes the file 2 seconds after a change, when it starts, when it stops, and when the date changes. When it cannot write the file, for example because Excel holds it open, the start page says `Het Excelbestand loopt achter`, the old file stays as it is, and Pennywise tries again every minute. A budget without anything in it does not replace an existing file.

### Go on without the app

1. Copy `Pennywise.xlsx` to a new name. Work only in the copy, because Pennywise overwrites the original if it runs again.
2. To change a line, change `Bedrag`, `Elke` or `Eenheid` on the sheet `Budget`. The totals and the shares follow.
3. To stop a line, set its `Bedrag` to 0.
4. To add a line, insert a row in its group and fill the columns. Copy the formulas of `Per maand` and `Per jaar` from another row. Make sure that the total of the group includes the new row.
5. To change an income, change `Bedrag per maand` on the sheet `Inkomen`. To add a person, add a row on the sheet `Inkomen` and a row in the share list under the budget, and widen the formulas of that list.
6. Look at the list `Wat later verandert` under the budget. These changes do not count in the totals. Make each one yourself on its date.

The sheet `Geschiedenis` does not get your changes. Keep your own notes of them.
