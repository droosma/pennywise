# Design

Pennywise is a page of numbers. The design makes them easy to read, compare and trust. Decided by the owner on 2026-12-30, after a budget of about 90 lines turned out to be unreadable.

Open the pages in a browser: [overview.html](overview.html), [budget.html](budget.html), [add.html](add.html), [import.html](import.html), [import-files.html](import-files.html), [proposals.html](proposals.html), [together.html](together.html), [move.html](move.html). All data in them is made up. [theme.css](theme.css) is the style sheet of the app: `src/Pennywise.Host/wwwroot/app.css` is a copy of it with only additions.

## Rules for numbers

1. **Each amount once.** Do not repeat an amount in another form on the same row, unless it is a different number: per month and per year are different, "312,40 per month" under "312,40 per month" is not.
2. **The unit is in the head of the column, once.** No "per month" on a row.
3. **Right-aligned, with digits of equal width** (`.n`), so that a longer number is a larger number.
4. **The cents are smaller and lighter** (`<small>,39</small>`). They are there to check, not to read first.
5. **One line of text per row**, 34 px high, 44 px on a phone. An explanation goes in the `how` column, and only when it is not the normal case. The budget is the exception: there every line says how often and when it comes, `every month` too.
6. **Weight shows the level:** group, line, part. Totals are bold, with a strong line above. No box around each row.
7. **Largest first**, with a thin bar for the proportion. The bar has no number: the number is beside it.
8. **A sheet is at most 56rem wide**, so a name and its amount stay close.
9. Show the summary first. Groups are closed on a phone and when a page is there to check something. A group opens to its lines.
10. **Totals are exact, rows are rounded to the cent.** A table has no row for the difference. When the rows do not add up, one muted line below the table says so, once per page. More than one cent for each row is not rounding: that is an error, shown as such and logged.

## Rules for color

| Color | Only for |
|---|---|
| Blue `--bill` | bills that are coming, and bars of proportion |
| Orange `--reserve` | reserved for emergencies |
| Teal `--buffer` | the buffer |
| Grey `--rest` | no purpose yet |
| Red `--trouble` | something is wrong, missing or not saved |

- A color always has a word beside it. The three colors pass the tests for color blindness and contrast, in light and in dark.
- Text is ink or muted, never one of these colors, except red.
- Links have the color of the text. A name in a table is not underlined until the pointer is on it.

## Rules for actions

- **What is not saved says so**, at the top (`.state`) and in a bar that stays at the bottom of the screen (`.savebar`) with the button that saves. Nobody has to scroll to find it.
- One filled button per page: the thing to do now. The others are plain.
- After saving, the next page says what was saved, with the numbers.

## Rules for editing

Examples: [edit.html](edit.html) and [update.html](update.html). Before, one amount took five clicks and three pages, and the group was closed again afterwards.

1. **Change it where you see it.** A line in the budget opens under itself, with the amount selected. Enter saves, Escape closes. The page comes back at the same place, with the same groups open and the line marked.
2. **What changes often is in the row; the rest is one link away.** In the row: name, group, amount, rhythm, from when. On the page of the line: stop, note, history. A line also moves to another group by dragging it; example: [budget-move.html](budget-move.html).
3. **Many amounts are one task, not many.** `Update all amounts` has a field for every amount, one date for all, and one button. Each amount is as the bill has it, per month or per year, with the old one beside it.
4. **Show the result before saving:** how many amounts changed, and the new total. Changed rows are marked.
5. **The same change is made once.** Two lines with the same name, amount and rhythm for two people, such as a health insurance, usually change together. The form of the one offers `Same for Sam, now also € 1.986,00`, with the tick on. The message after saving names both. Lines that only share a group and an amount are offered with the tick off: that can be a coincidence. What was changed together before is ticked the next time.
6. **Undo instead of "Are you sure?"** for a change that can be taken back. Undo adds the old amount to the history; it removes nothing.
7. A default that is right most of the time: a change counts from the first day of the next month, and in November and December from 1 January.
8. A refused form keeps everything that was typed, and goes to the first field that is wrong.
9. The keyboard is enough: Tab goes from amount to amount, in the order of the page.

## Rules for answering a question

Example: [question.html](question.html). Before, every question had the same list of 57 lines with small boxes.

1. **One question at a time**, with how many are left. `Save and next` goes on; `Skip` leaves it for later.
2. **The payment first:** who, how much, when, and what the bank says about it. It stays the same size, whatever is chosen.
3. **At most three lines that fit best**, on top, each with the reason in words: `same amount`, `chosen last time`, `the name fits`. The guess of the model is one of them.
4. **A line with parts is one choice:** `Local taxes, all 7 parts`. The parts themselves are in the full list.
5. **Type to find** any other line. Enter takes the line that is marked: a line with exactly that name first, then a name that starts with it, then a name that has it, and only then a line whose person or group has it. Without script, all lines are in sight below their headings, and each line is a button.
6. **The whole row is the button.** What is chosen is a filled row with a check mark, not only a small box.
7. One press saves and goes on. After `More lines`, what is chosen is repeated in the bar at the bottom, beside the button.

## Rules for guesses of the app

Example: [together.html](together.html). The first version had a tick at every group, all on, and one button for everything. The payments of a group were there twice: in a sentence and in a list. The owner did not feel in control.

1. **Nothing is chosen beforehand.** A guess is a question with `Yes` and `No`, of the same weight.
2. **Each answer is saved at once** and stays in its place as one muted line with `Undo`. There is no button that saves everything.
3. **Show the payments, not a sentence about them:** one row for each payment with the name, the date and the amount with its sign, below each other.
4. **What `Yes` does is said once**, below the heading of the kind.
5. A series, such as twelve deposits, can be answered at once (`Yes, all 12`) and for each month.
6. What needs no answer is one closed line at the end.
7. The text of the bank and the reason of the model are behind one click. The reason is in the language of the screen.

## Rules for lists and forms

Examples: [transactions.html](transactions.html), [choose.html](choose.html), [budget-when.html](budget-when.html), [line.html](line.html), [accounts.html](accounts.html), [balances.html](balances.html). On 2026-12-31 the list of transactions was 6,500 pixels high for 50 payments, because each payment repeated `Placed by`, `Place differently` and `What the bank says`. Settings, accounts and a budget line were bare forms.

1. **A row is one line, at most 48 pixels high** on a wide screen, two lines on a phone. It says who, what for and how much. All the rest is behind a click on the row, where the buttons are too.
2. **Nothing is on a page once for every row** when it is the same for every row: no repeated link, label or button.
3. **Whose comes first.** A personal line has the name of the person in a badge before it, and the group small behind it: `[Sam] Insurance  Motorcycle`. Never `Motorcycle · Sam`. A joint line has no badge.
4. **Choosing a budget line:** what fits best, then `Joint`, each person and `Not in the budget` as tabs, then the groups with all their lines in sight. No list of groups with only a number behind it. The tab of the person who paid is open.
5. **Many of the same are answered at once, on every list of transactions.** Examples: [many.html](many.html), [many-find.html](many-find.html). There is one list of what is to do: `Transactions`, filter `To do`, where payments that are alike are one row that opens. Each row has a tick at the left; a click on the tick ticks it, and a click on the row opens it. A bar at the bottom puts the ticked payments on one line. The bar has a search field for any budget line. Ticks are only of the user: the app never sets one.
6. **Long lists have headings** that help: the month, with the sums of that month.
7. **Filters are chips** that show how many there are to do. One search field finds names, amounts and budget lines.
8. **A question about a line is asked in its own row**, not on a page with questions about many lines. Many answers of one kind, such as the balances of all accounts, are rows with the field at the right, not a column of labels and wide fields. A field is as wide as its answer.
9. **One change is one sentence:** `312,40 every month from January 2027`, `Save`. What is seldom needed, such as a correction or a stop, is closed below it.
10. The menu with the name and `Sign out` is one row from 1100 pixels.
11. **A page is judged with the full made-up household**, dark and light, at 1280 and 390 pixels: more than 50 budget lines, three budgets, a year of payments. A page that is only seen with three rows has not been seen.
12. **A history answers "what did it do to the total?"** Example: [history.html](history.html). First the difference in the year, then one row for each change: from when, which line, was, is, and the difference per month. Who typed it and the note are behind a click. What does not change an amount is behind one link, and the first import is not a change.
13. **The timeline shows where money goes.** Example: [timeline.html](timeline.html). Time runs down, the newest at the top; each account is a vertical line. A payment is a dot on its account, with the budget line behind the colour of its group; a move between own accounts is one curved line. A payment without an answer stands out in the colour for attention, and is answered in place. A colour never stands without its name, and the list has the same payments.
14. **A name says who or what it was,** not which bank or account holder. Example: [names.html](names.html). A payment to a familiar account has its description as the name and the account as a small label with an arrow. A payment request has the name of the other person. One shop has one name, whatever its branch or terminal. A name that the model made says so. The text of the bank is always one click away.
15. **What belongs together counts once.** Example: [event.html](event.html). Costs at the left, what came in for them beside it, and the rest with where it goes.
16. **What is saved shows three things:** what it costs per month now, what is there, and what it is for. Example: [saved-for.html](saved-for.html). Full and extra are good news, in words and not only in a colour.
17. **A tag says what was bought, a budget line says who pays for it.** Examples: [tags.html](tags.html), [tag-give.html](tag-give.html). A tag is never asked for. What has no tag is fine, and is no task.
18. **What you paid for somebody else is a chain, and ends at your part.** Examples: [to-get-back.html](to-get-back.html), [shared-cost.html](shared-cost.html). A lane for each account and each other side, an arrow for each payment in the order of time, and below each own account what is left. The same numbers stand beside it as text.

## Rules for the layout of every page

Examples: [shell-overview.html](shell-overview.html), [shell-todo.html](shell-todo.html), [shell-budget.html](shell-budget.html), [shell-accounts.html](shell-accounts.html). Look at them at 1920, 1280 and 390 pixels. They go before older examples where these show the menu at the top.

1. **The menu is at the left** and can be made small: then only the signs stay. The choice is remembered. Below 820 pixels it is a bar at the bottom with the four places that are used most, and `More`.
2. **Every page is in the menu, or one click away from a page in the menu.** A page that is only found from a message does not exist for the user. One subject has one page: not two pages about accounts, not two lists of what is to do.
3. **The width is used.** A page is as wide as the window, up to 1680 pixels. More width gives more information, not longer lines: first more columns, then the details beside the list, then more blocks next to each other. A sentence stays at most 44rem wide.
4. **Details open at the side** from 1400 pixels, and below the row on a smaller screen. The list stays where it is. The address holds which row is open.
5. **The title is at the left, what you can do is at the right of it,** with one filled button for what is done most.
6. **Each form has one filled button that says what it does:** `Save`, `Add`, `Import`. It is in sight without scrolling. A choice has a visible tick or ring, also before it is chosen. A step that shows what would change is extra, never in the way.
7. **Where am I?** The menu marks the page, and a page below it has a link back with the name of the page above it.

## Rules for messages

Example: [saved.html](saved.html). The first version of the message after saving had five sentences and nine amounts for a change of € 1,25.

1. **Say what changed, not how it was calculated:** the name of the line, the old amount, the new amount, and from when.
2. **One effect, in one unit:** the total of the budget per month, with the difference. Not also per year, and not the difference of the line when it is the same number.
3. **At most three short lines and one link.** What somebody can look up on the page behind the link is not in the message.
4. **Repeat what was typed only when it could be read in two ways**, for example `1.234`. `400` cannot.
5. A message that asks for something starts with what to do.
6. No difference: only `Saved. Nothing changed.`

## Rules for news and warnings

Examples: [notice.html](notice.html), [move.html](move.html). The first version of "the deposit changes" was one paragraph of five sentences with five amounts, and what each person has to pay was not in it.

1. **One subject, one line.** The line says what happens and from when, at most 80 characters and one amount.
2. **First the answer to "what does this mean for me":** the new amount per person, not the causes.
3. **Two or more amounts stand in columns**, never in running text. The same holds for three or more names.
4. **The reasons are behind one click:** `Why: 3 changes`. Each reason is a row with a name, a short word such as `new`, `stops` or `only in January`, and an amount. The rows add up to the total below them.
5. **The same change for two people is one row:** `Health insurance, Kim and Sam`.
6. **A question to the user is a question with a button**, without the explanation of what the app does until then.
7. At most three of these on a page. The one that needs something from the user stands first.

## Limits

No script, font or picture from elsewhere. Our own small scripts, such as [edit.js](edit.js), only add comfort: focus, a live count, a live total. Every page works without them. Every page works at 390 px without scrolling sideways.
