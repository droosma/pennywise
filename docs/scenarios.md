# Scenarios

A scenario answers "what if", for example when an income stops. It is kept apart from the budget: it never changes the real incomes, the budget or the Excel file.

The menu item `Scenarios` (`/scenarios`) lists the scenarios with the month in which each starts. Make a new one with a name and a start month, copy one, or remove one. Pennywise asks before it removes.

## The form

A new scenario starts with the real income of each person, without an end. The scenario is kept as soon as you make it. Changes in the form are kept only when you select `Save`.

| You want to | Do this |
|---|---|
| End a salary | Enter the last month and select `Salary stops after this month`. It ends the first income of that person |
| Add a benefit | Select `Add a benefit` and type the net amount per month. For a benefit that goes down, add a step for each amount |
| Add a later income, such as a new job | Select `Add an income`, then type the net amount per month. The row is called `New job`, and you can change the name. It starts in the month after the last month of the row above it. If that row has no last month, type the start month, and give the earlier income a last month when it stops |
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

## A worked example

All names and amounts are made up. Alex has € 3.000 net per month and Sam € 2.000. The budget costs € 3.030 per month:

| Budget line | Per month |
|---|---|
| Rent | € 1.600 |
| Groceries | € 600 |
| Power | € 200 |
| Holiday (a saving line) | € 200 |
| Phone and sport of Alex | € 150 |
| Phone and sport of Sam | € 150 |
| Municipal taxes, € 600 per year | € 50 |
| Home repairs, a reserve of € 600 per year | € 50 |
| Streaming | € 30 |

The scenario `Alex loses the job` starts in March 2027:

- The salary of Alex stops after March 2027.
- A benefit of € 2.000 follows in April and May 2027, then € 1.800 from June 2027 up to and including February 2028.
- Severance pay of € 4.000 is a one-off amount in April 2027.
- The savings that count are € 6.000, of which € 3.000 must not be touched.
- `Streaming` can go and `Groceries` can be cheaper, € 500, both from April 2027. `Holiday` is a saving line, so it starts as `Can go`.

| Period | In per month | Out per month | Left or short | Savings at the end |
|---|---|---|---|---|
| March 2027 | € 5.000 | € 2.830 | € 2.170 | € 8.170 |
| April and May 2027 | € 4.000, and € 4.000 once in April | € 2.700 | € 1.300 | € 14.770 |
| June 2027 up to and including February 2028 | € 3.800 | € 2.700 | € 1.100 | € 24.670 |
| March 2028 and later | € 2.000 | € 2.700 | -€ 700 | € 700 less each month |

The savings are used up in September 2030, after 42 months. At the end of that month they are € 2.970, which is below the € 3.000 that must not be touched.

`The largest cuts first` shows what each cut does:

| Cut | Per month | Savings last |
|---|---|---|
| Holiday | € 200 | 9 months longer |
| Groceries | € 100 | 5 months longer |
| Streaming | € 30 | 1 month longer |

### A new job later

Alex finds a job of € 2.500 net per month that starts when the benefit ends. On the form, select `Add an income` under the income of Alex. The new row is called `New job` and starts in March 2028. Type `2500` and select `Save`.

From March 2028 the money in is € 4.500 per month and € 1.800 is left each month. The savings are not used up within 5 years.

## What is counted

- Each joint and personal budget line, as its average per month. A yearly bill of € 600 counts as € 50 each month.
- A reserve at its average cost, also when it is already full.
- A refund as money that lowers the costs.
- The incomes and one-off amounts of the scenario, as you typed them.
- The savings that you typed. Pennywise does not read them from an account or from the pot.

The scenario follows later changes of the budget. A line without a choice costs what the budget says, and a line with `Can be cheaper` keeps your amount. A new saving line starts as `Can go`, every other new line as `Stays`. The incomes are copied when you make the scenario, so a later change of the real income does not change them.

## What is not counted

- Interest on the savings.
- Tax. Type net amounts, also for a benefit or severance pay.
- Bills in their real month. A large yearly bill can leave less in one month than the result shows.
- The amount and the duration of a benefit or of severance pay. You type them.
- Your payments from bank files.
