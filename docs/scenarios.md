# Scenarios

A scenario answers "what if", for example when an income stops. It is kept apart from the budget: it never changes the real incomes, the budget or the Excel file.

The menu item `Scenarios` (`/scenarios`) lists the scenarios with the month in which each starts. Make a new one with a name and a start month, copy one, or remove one. Pennywise asks before it removes.

## The form

A new scenario starts with the real income of each person, without an end. The scenario is kept as soon as you make it. Changes in the form are kept only when you select `Save`.

| You want to | Do this |
|---|---|
| End a salary | Enter the last month and select `Salary stops after this month`. It ends the first income of that person |
| Add a benefit | Select `Add a benefit` and type the net amount per month. For a benefit that goes down, add a step for each amount |
| Add severance pay or holiday pay | Select `One-off amount` |
| Add a large bill that is coming | Select `One-off amount` and type the amount with a minus, for example `-2.500` |
| Type the savings | `Savings that count`, and under `Of this, do not touch` the part that must stay |

The amount and the duration of a benefit for your situation come from UWV. Pennywise does not calculate them.

A month without any income of a person is allowed. The page names these months. In a browser without a month picker, type a month as `2027-03`.

## What can be cut

On the page of a scenario, select `What can be cut` (`/scenarios/{id}/kosten`). The page shows the joint and the personal budget lines. For each line, choose `Stays`, `Can be cheaper` with a new amount per month, or `Can go`, and the month from which the choice counts. The first month is the start of the scenario.

A saving line starts as `Can go`. Every other line starts as `Stays`. `Everything in this group can go` sets all lines of one group. The choices are kept only when you select `Save`.

The page shows for each line, group and the total: the amount now, the amount in the scenario and the difference. The amounts are per month, in the latest month from which one of your choices counts. A line that you add to the budget after you saved the choices has the word `new`.

## The result

Select `Result` (`/scenarios/{id}/uitkomst`). The first sentence says in which month the savings are used up, or that they do not run out within 5 years. Used up means below the amount that you must not touch.

| Part | What it shows |
|---|---|
| `Now and in the scenario` | A row for each period in which income and costs stay the same, with what is left or short per month. Open a period for the income of each person, the costs per group and line, and the share of each person in the joint costs |
| `The largest cuts first` | What each cut saves per month, and how much longer the savings last because of it |
| `The savings` | A line of the savings at the end of each month, with the amount that must not be touched. `Month by month` shows the same amounts in a table |
| `Compare with` | A second scenario in the next column. On a phone it is below the first one |

`Now` is what the budget page shows today. A reserve that is already set aside takes a smaller deposit there, or none. The scenario counts the average cost of every reserve, and the page says so.

Interest, tax and bills in their real month are not counted. Every cost counts as its average per month.
