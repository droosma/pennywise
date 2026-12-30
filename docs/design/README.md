# Design

Pennywise is a page of numbers. The design makes them easy to read, compare and trust. Decided by the owner on 2026-12-30, after a budget of about 90 lines turned out to be unreadable.

Open the pages in a browser: [overview.html](overview.html), [budget.html](budget.html), [import.html](import.html), [proposals.html](proposals.html). All data in them is made up. [theme.css](theme.css) is the style sheet of the app: `src/Pennywise.Host/wwwroot/app.css` is a copy of it with only additions.

## Rules for numbers

1. **Each amount once.** Do not repeat an amount in another form on the same row, unless it is a different number: per month and per year are different, "299,39 per month" under "299,39 per month" is not.
2. **The unit is in the head of the column, once.** No "per month" on a row.
3. **Right-aligned, with digits of equal width** (`.n`), so that a longer number is a larger number.
4. **The cents are smaller and lighter** (`<small>,39</small>`). They are there to check, not to read first.
5. **One line of text per row**, 34 px high, 44 px on a phone. An explanation goes in the `how` column, and only when it is not the normal case: a monthly bill has none.
6. **Weight shows the level:** group, line, part. Totals are bold, with a strong line above. No box around each row.
7. **Largest first**, with a thin bar for the proportion. The bar has no number: the number is beside it.
8. **A sheet is at most 56rem wide**, so a name and its amount stay close.
9. Show the summary first. Groups are closed on a phone and when a page is there to check something. A group opens to its lines.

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

## Rules for messages

Example: [saved.html](saved.html). The first version of the message after saving had five sentences and nine amounts for a change of € 1,25.

1. **Say what changed, not how it was calculated:** the name of the line, the old amount, the new amount, and from when.
2. **One effect, in one unit:** the total of the budget per month, with the difference. Not also per year, and not the difference of the line when it is the same number.
3. **At most three short lines and one link.** What somebody can look up on the page behind the link is not in the message.
4. **Repeat what was typed only when it could be read in two ways**, for example `1.234`. `400` cannot.
5. A message that asks for something starts with what to do.
6. No difference: only `Saved. Nothing changed.`

## Limits

No script, no font or picture from elsewhere. Every page works at 390 px without scrolling sideways.
