# Budget

This page is about the budget and income in Pennywise, their history, and the Excel file that follows them. The screens are in English. The Excel files use Dutch words.

There is one joint budget (`Joint`, in the Excel files `Gezamenlijk`) and one for each person. A budget has groups, a group has lines, and a line can have parts, for example the interest and the repayment of a mortgage.

The menu item `Budget` (`/budget`) shows one budget with the totals per month and per year. The tabs select the joint budget or the budget of a person. The groups are from large to small. Select a group to see its lines, and select a line to change its amount [in its row](#change-an-amount-in-its-row). `Update all amounts` changes [many amounts in one save](#update-all-amounts). Under the budget, `Income and share` shows the income of each person and their share of the joint costs. The share follows the income.

To fill an empty budget, use the [start sheet](#start-sheet) or add the lines yourself with `Add a line` and `Enter an income`.

## Add a line

`Add a line` opens the form for a new line. Each group also ends with `Add to <group>`. That link opens the form with the group and the budget filled in, and after `Save` you come back to the group.

| On the form | What to put in it |
|---|---|
| `What is it?` | The name of the line. The form offers the names of the chosen group |
| `For whom, or which part?` | A person or a part, for example Kim or Interest. Leave it empty when there is only one. The form offers the persons, and the parts that this name already has |
| `Amount`, `Every`, `Period` | How much and how often |
| `Counts from` | From when |
| `Kind` | One of the [kinds](#kinds). `Refund` is under `More` |
| `In which group?` | The group |
| `Who pays?` | `Joint`, or a person, who pays from their own account. A person who is missing needs an income first |

Below the fields, a preview shows where the line goes and what it costs per year, for example `People > Medicines > Kim, € 250,00 per year`. Without script there is no preview.

When a name gets its first part, the line that had no part shows as `Other` on the screen. Its amount counts once. The form uses the spelling of a group and a name that the budget already has.

The form refuses a line when the budget has a line with the same group, name and part, and that line does not stop before the new one starts. The message links to that line.

## Names that are there already

A group or a name that differs only in capitals, or in spaces at the ends, gets the spelling that the budget has. A group of lines that all have stopped does not decide the spelling when a running group has another one. Each budget has its own spelling.

Pennywise refuses a second line with the same budget, group, name and part for the same period. This applies when you add a line, change its name, group or owner, move it, give it an earlier start or a later stop, and to the [start sheet](#start-sheet). The message is at the field and links to the line that is there. In the row of a line, and when you drag, all parts move together. There the name must be free in the group, whatever the parts. Pennywise does not join two lines or two groups.

## Lines

### Kinds

Each line has a kind (`Kind`).

| On the line form | In the Excel files | Meaning |
|---|---|---|
| `Bill` | `Rekening` | A bill that will come |
| `Reserve` | `Reservering` | Money for something that may not happen |
| `Saving` | `Sparen` | Money for a goal |
| `Refund` | `Teruggave` | Money that comes back. It makes the totals lower |

### Rhythms

The rhythm says how often the amount comes: each N weeks, months or years. You type the number in `Every` and select the period. On the line form, the number is at most 600 weeks or months, or 50 years.

| Rhythm | Per year |
|---|---|
| Each N months | amount × 12 ÷ N |
| Each N years | amount ÷ N |
| Each N weeks | amount × 365.25 ÷ (7 × N) |

The amount per month is the amount per year ÷ 12. Pennywise rounds only what it shows. Totals are exact. When the rounded rows do not add up to the shown total, one line below the table says `Rows are rounded to the cent, the total is exact.` A difference of more than one cent for each row is not rounding. The page then shows an error, and Pennywise writes it to the log.

### Paid through the joint account

A personal cost can be part of a joint bill, for example a personal insurance in the package of the household. Tick `Paid through the joint account` on the form of a new line or on the page of the line. Only a personal line has this tick. The history keeps each change of it. The tick has no date: it also counts for the past. When you move the line to the joint budget, the tick goes away.

- The line stays in the budget of the person. The joint total, the shares and the scenario costs do not change.
- A payment of the joint account or of the savings account for bills can be split over joint lines and this line. The list of lines shows it under `Personal, paid through joint`. A rule can name it.
- The transaction list and `Change the budget line` say when such a bill is more or less than its lines. They say it only when all lines have the same rhythm and no line is a reserve or a refund.
- The person deposits their share plus this amount per month.
- A bill or a reserve with this tick that does not come every month is in the [pot](pot.md), because the joint account pays it, with money that waits for it.

## Calculate an amount

The amount of a line can come from a calculation: rows of an amount times a price. On the page of a line, `How is this calculated?` opens it at `/budget/regel/<number>/berekening`. A line without a calculation offers templates: `Power and gas`, `Water`, `Car per kilometre` and `Own rows`.

| Kind of row | What you type |
|---|---|
| `every day`, `every month`, `every year` | A price |
| `per unit used` | How much, and the price of one unit |
| `per kilometre driven` | How far one litre goes, and the price of a litre |
| `wears out after` | How many kilometres it lasts, and the price to replace it |
| `percentage` | A percentage of the rows above it in the same block |

`Kilometres a year` is typed once, for all rows that need it. A price can be below zero and can have five decimals. Only the result is rounded to the cent. A year with 29 February has 366 days.

Select the name of a row to rename it, to move it up or down, or to take it away. `Add a row` adds one. The totals follow while you type. Without script, `Calculate` does that.

`Use in the budget` gives the line a new amount from the date in `Counts from`, in the rhythm of the line. It is refused when a number is missing, and the message names it. The calculation is kept with the amount. `Earlier calculations` lists them with what changed in price or usage, and opens each one as it was.

In the budget, a line with a calculation shows `calculated`, and its row shows `Open the calculation` in place of the fields. You can still type an amount on the page of the line or in `Update all amounts`. Then the line says that it no longer follows its calculation. When the typed amount counts from a later date, the message names that date.

## Meters

`Meters` on the budget page (`/budget/meters`) keeps meters, each with a name and a unit, and their readings with a date.

- Type a reading in one line: the meter, the number and the date, which is today unless you change it.
- A reading that is lower than the last one asks `New meter, or a mistake?`. A new meter counts from 0. When you replace a meter, first type the last reading of the old one, with the day before. When the app has no reading of the old meter, tick `New meter, it started at 0` at the first reading of the new one. Do this also before you import a history with a replaced meter.
- Of two readings on one day, the last one counts. Both are kept. To correct a number, type it again with the same date.
- A reading with a wrong date or for the wrong meter: select `Remove` in the readings of the meter. `Undo` puts it back. An import does not add a removed reading again. You cannot remove a reading when a later one would then be lower: remove the later one first.
- `Import a CSV file` takes the columns `date;meter;reading`, with the meters added first. The same file twice changes nothing. A file with a wrong line saves nothing.
- `Rows that a meter counts` connects a usage row of a saved calculation to a meter, or to one meter less another. The units must be the same. A row that you rename loses its meter.

Beside a connected row, the calculation shows `last 12 months`, counted between readings in proportion to the days. With less than a year of readings it shows the usage since the first one. From 90 days it also expects a year at the same rate, and for gas and panels says that the season makes this uncertain. When that differs more than 10% from the row, `At this rate it will be …` opens the calculation with that number filled in. The budget only changes with `Use in the budget`.

## Change an amount in its row

A line opens under itself with the amount, the rhythm (`Every` and `Period`) and the date (`From`). Type the amount and press Enter, or select `Save`. The page comes back at the line. Escape closes the line again. The link `Name, group, stop, history` goes to the page of the line.

`From` proposes the first day of the next month, and in November and December 1 January. It is never before the start of the line.

Pennywise offers other lines that can change in the same save. These lines have the same budget, kind, amount and rhythm on the date in `From`:

| Line | Tick |
|---|---|
| Another part of the same name in the same group | On when both parts are persons of the household, else off |
| A line without a part in the same group, when this line has no part | Off |

The last choice goes before this table. Lines that changed together are ticked, and a line that you left out is not. More than six other lines are folded. All lines of one save are saved together or not at all, and each one gets its own row in the history.

`Undo` in the message takes the new amounts out again, so the budget is as before the save. An amount that you save later counts as if the undone save did not happen. The history keeps both changes. Pennywise refuses it when somebody changed one of these lines after your save. A new amount on the page of a line also has `Undo`. It takes back the amount and the rhythm, not a new name or group.

## Use the extra

When a line has more than its goal, the budget of that person or the joint budget shows a button such as `Use € 105,50 extra…`. The start page names the lines with extra. Nothing asks you to use it: leave it, and you can spend more one time.

The page lists each line with extra. Per line, type how much (all of the extra is filled in, an empty field leaves it) and choose where it goes. Then select `Save` once. You can use more than the extra, up to what is there. The message then says what the line has left.

- **To an account of yours:** the lines go down at once and Pennywise says which transfer to make at your bank. Pennywise never moves money. See [Expected transfers](accounts.md#expected-transfers).
- **To another line:** only the two lines change. A line below zero has a button `Fill up from the extra of …`.

The page of a line shows what was moved, with who, when and why. `Undo` puts it back from today. When the transfer was already seen, the message says that the money is in that account.

For a line of every month that keeps saving, with 12 months of payments, the page also says what the line was never below in those months.

## Deposit

`Deposit` (`/budget/inleg`) shows what goes into the joint account this month and next month, for each person and in total, and says in words why next month differs. When it differs, the start page says so too. The same change in two parts of a line, or for two persons, is one reason with the sum. A reason for the parts of one budget names the parts, or their number from three, and its name opens that budget at the line. A reason for two or more persons names the persons and not the parts. The name of each person opens the line of that person.

For a person with a line that is [paid through the joint account](#paid-through-the-joint-account), the page shows the `Share` and `Your own costs in joint bills` with the lines. When deposits of a month are placed and the amount of such a line is missing, the page names the line.

Under `Deposits of <year>`, the page shows for each month and person what it should be, what came in and the difference. Select an amount that came in to see its payments. A difference of less than € 1 is not named. When nothing came in after the day the month starts, the page says `not received yet`. When a deposit waits for your answer on `Do these belong together?`, the page says `waiting for your answer`. The months start with the first month for which a deposit is placed.

When the share of next month differs by more than € 1 from what a person deposited last, the page says from which month the standing order must change. The sentence goes away when the new amount comes in, also when the deposit still waits for your answer. While only a part of this month or next month is in, and the month before was right, Pennywise looks at the month before. When the share of a person drops to 0, the sentence says to stop the standing order. It goes away when a deposit of another person comes in for a later month than the one in which yours must stop. The start page shows this sentence, and a deposit of this month that is late.

A [reserve](pot.md) counts for what is added to it in the month: 1/12 of its yearly amount, or less when that is enough to fill it. A full reserve does not count. The budget page shows it as `full, does not count`, with 0 per month and per year. When the yearly amount changed after the first day of the month and the reserve does not hold the new amount, the page shows `does not count this month`. What a reserve needs is decided on the last day before the month starts. So a reserve that fills, or that you use, changes the deposit from the day the next month starts. An amount that you type at `Set aside now` in the row of the reserve counts the same way. Until then, the deposit uses the amount that you typed before, or none. Pennywise keeps the earlier amounts.

### The month of the household

Below the amounts, `The new month starts on day` sets when your month starts, for example day 20, when the salaries come in. It is day 1 to start with: the calendar month. Choose 1 to 28 or `last day` and select `Save`. Pennywise then says `The new month started on 18 December. The next one starts on 20 January.`, with `Undo`.

With another day than 1:

- A month that would start on a Saturday, a Sunday or a Dutch public holiday starts on the last workday before it: New Year's Day, Easter Monday, King's Day, Ascension Day, Whit Monday and both Christmas days.
- A month that starts on day 16 or later has the name of the next calendar month. The period from 18 December is `January`.
- The next deposit is the day the next month starts. A deposit at most 10 days before it is of that month. A month name in the description still decides.
- `not received yet`, the standing orders, `Can go to`, `May come back`, what is set aside for bills and reserves, `Coming up`, the next 12 months and the headings on `Transactions` and the timeline follow these months.
- The date from which an amount or an income counts, `Accounts` with its 1 January, the history, scenarios and the month of a yearly bill follow the calendar.

A change of the day changes no payment, rule or answer. A deposit that is already placed keeps its month. The change is in the list of changes on `What changed in the budget`.

## The month of a bill

Each row says how often the amount comes, and when: `every month`, `every year in April`, `every 3 months, next in February`. The month is the month that you typed, or else the month of the last payment.

A bill that comes less than once a month and has no known month asks `in which month?` in its row. Choose a month and Pennywise saves it at once. With the keyboard, press Enter after you chose, or select `Set`. `Undo` in the message takes it away. The chip `Without a month` shows only these lines. It is gone when there are none.

To change a month, select the line and choose at `In`. `Update all amounts` has the month too, and `Add a line` asks it for a new bill. When the payments of a yearly bill came in another month two years in a row, the row says so and offers `Use` with that month.

For a reserve that the joint account pays, the row that opens also has [`Set aside now`](pot.md). One `Save` saves it with the amount. `This is right` confirms the amount that Pennywise shows when nobody typed it.

## Update all amounts

The page `/budget/bijwerken` has a field for each amount of the budget, with the amount of today and the rhythm beside it. On a phone, the amount of today is not shown. The tabs select the joint budget or the budget of a person. What you type on one tab stays when you open another tab. `Counts from` is one date for all amounts, with the same default as in the row of a line. Enter goes to the next amount. You cannot change a rhythm, a name or a new line on this page.

The bar at the bottom shows how many amounts changed, the new total per month and the difference. After you change the date, select `Check` to see the total of that date. A [reserve](pot.md) counts in the total as on the budget page, and its row says when it does not count. After you change the amount of a reserve, select `Check` to see the total. Without script, `Check` shows the count and the total. When two persons had the same amount for a line and you change the amount of one of them, the other row shows the button `Same for` with the name of the first person. The browser warns you when you leave the page with changes that are not saved.

`Save all` saves only the changed amounts, all together or not at all. `Undo` in the message takes all of them back. Pennywise refuses it when somebody changed one of these lines after your save.

Nothing is saved, and what you typed stays, in these cases:

| Case | What the page shows |
|---|---|
| A wrong amount | A message at the field. The cursor goes to the first wrong field |
| Somebody changed a line after you opened the page | The name of the line and what you typed for it. The field shows the new amount |
| A line is different on the chosen date | The amount and rhythm of that date. Check what you typed, and save again |
| A line does not count on the chosen date | A message at the field |

## Start dates and changes

A new amount does not replace the old one. It has a date from which it counts (`Counts from`). The form proposes the first day of the next month, in November and December 1 January, or the start of the line when that is later.

| You want to | Do this |
|---|---|
| Add a line | [`Add a line`](#add-a-line). The line counts from its date. Before that date it is not in the budget |
| Change an amount or a rhythm | [In the row of the line](#change-an-amount-in-its-row). The old values count until the new date |
| Correct a wrong amount | Save the right amount with the same date |
| Stop a line | Select the line, then `Name, group, stop, history`, and use `Stop from`. The line counts until that date. A line that stops on its start date never counts |
| Take back a stop | Open the page of the stopped line and select `Keep this line after all`. The line has no stop date any more, also for the past since that date. The history keeps the stop and this change. `Undo` in the message stops the line again on the same date. Pennywise refuses it when another line with the same owner, group, name and part counts now or starts later |
| Change the group, name or part | Select the line, then `Name, group, stop, history`, and type the new name. The new name also shows on earlier dates. A name that a line already has is [refused](#names-that-are-there-already) |
| Change the income | `Incomes`. Type the income per month of one person and the date |

The kind of a line and whose it is (`Whose`) cannot change. Stop the line and add a new one.

A new amount must start before the stop date of its line. A later amount that you saved before stays, and counts from its own date.

After you save a new line, a new amount, a stop date or an income, a short message shows the name, the old and new amount, the date from which it counts, the new total per month and the difference. It links to the budget of that month. A new name alone shows only the old and the new name.

An amount such as `1.234` can be read in two ways. Pennywise saves € 1.234,00, says so in the message and offers `I meant € 1,23`. That link opens the form with € 1,23 filled in. Nothing changes until you save.

To see the budget of another day, select `Another date` on the budget page, choose a date and then `Show`. The amounts are of that date, and the names are those of now.

## History

`What changed in the budget` (`/budget/geschiedenis`) shows one budget and one year. It starts with what all changes of the year did to the total per month. Then each change of an amount is one row, by the date from which it counts, with the old and new amount and the difference per month. Select a row to see who typed it, when, and the note. Changes that start later are below the sum. `Biggest first` puts the largest difference on top.

The amount at the start of the year and the amount now or at the end open the budget of that date. In the first year of a budget, the amount at the start has no link when the budget of the first day shows another total, for example after a change that counts from that day. Changes without another amount, such as a new name or an income, are behind a link at the bottom.

For one line, select the line, then `Name, group, stop, history`, and then `What changed in the amount of this line`. Nothing in the app changes or removes the history.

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

Each sheet holds at most 2000 rows, and a text at most 100 characters. `Van`, `Groep`, `Regel` and `Onderdeel` together must be different on each row. Capitals do not make them different, and an empty `Onderdeel` is the same as `Other`.

`Check the file` shows the groups and totals, and saves nothing. The page says `Not saved yet`. When a row is wrong, the page names the sheet and the row. When all rows are right, `Save as my budget`, at the bottom of the screen, saves them. These amounts have no start date: they count from the beginning. Pennywise keeps no copy of the file.

## The Excel file

Pennywise writes `Pennywise.xlsx` again after every change of the budget, the income, the payments or the settings, so that you can go on if Pennywise ever stops. It never reads the file, and it overwrites what you change in it.

The file is in the [data folder](../README.md#data-folder), or in the folder of the setting `Excel__Folder`. It holds your budget, your income and what each reserve holds. If you put it in a synced folder, the sync service gets it. It does not hold your payments.

| Sheet | What it holds |
|---|---|
| `Budget` | The budget of the date in `Stand op`, one row for each line or part, with formulas for per month, per year, the totals and the shares. `Gereserveerd` is what each reserve holds on that date. A full reserve has 0 per month, and a reserve that is almost full has only what it still needs. Below them, what changes later |
| `Inkomen` | The income of each person on that date |
| `Geschiedenis` | Every change, the newest first. The text of a change is in English |

Pennywise writes the file 2 seconds after a change, when it starts, when it stops, and when the date changes. When it cannot write the file, for example because Excel holds it open, the start page says `The Excel file is behind`, the old file stays as it is, and Pennywise tries again every minute. A budget without anything in it does not replace an existing file.

### Go on without the app

1. Copy `Pennywise.xlsx` to a new name. Work only in the copy, because Pennywise overwrites the original if it runs again.
2. To change a line, change `Bedrag`, `Elke` or `Eenheid` on the sheet `Budget`. The totals and the shares follow.
3. To stop a line, set its `Bedrag` to 0. A full reserve counts again when you make its `Bedrag` per year higher than what it held at the start of the month.
4. To add a line, insert a row in its group and fill the columns. Copy the formulas of `Per maand` and `Per jaar` from a row without a value in `Gereserveerd`. Make sure that the total of the group includes the new row.
5. To change an income, change `Bedrag per maand` on the sheet `Inkomen`. To add a person, add a row on the sheet `Inkomen` and a row in the share list under the budget, and widen the formulas of that list.
6. Look at the list `Wat later verandert` under the budget. These changes do not count in the totals. Make each one yourself on its date.

The sheet `Geschiedenis` does not get your changes. Keep your own notes of them.
