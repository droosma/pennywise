# Pennywise: design

A self-hosted budget app for a household. It answers one question first: **how much of the money in the bills account must stay there, and how much is free to spend?**

Each topic is marked **Decided**, **Proposed** or **Open**. Do not build on an Open topic.
This repo is public. All amounts and names in it are made up.

## Principles

- **Decided:** no financial data leaves the house. No bank link through a third party, no cloud AI, no telemetry.
- **Decided:** the data stays usable without the app.
- **Decided:** the software is public, the data never is. Real data lives outside the repo. `scripts/check-private.sh` refuses data files, bank account numbers and a private list of words, in the commit hook, in `factory verify` and in CI.
- **Decided:** both partners can see everything, including each other's personal budget.

## Words

| Word | Meaning |
|---|---|
| Joint account | Both partners pay in every month. Monthly bills are paid from it |
| Bills account | Holds money for bills that do not come every month |
| Float | What must stay in the bills account for bills that are still to come |
| Free to spend | Bills account − float − safety buffer |
| Pot | Savings with a goal, in an account of its own (**Decided:** not in the bills account) |

## Budget

**Proposed.** Three budgets: joint, and one for each partner. A budget has groups, a group has lines, and a line can have parts (a mortgage has interest and repayment).

Each line has:

- an amount and a **rhythm**: every month, every N months, every N weeks, or once a year in a given month;
- a **start date**. A new amount is a new row with a new start date. Old rows are never changed, so any past year can be shown as it was;
- a **kind**:
  - `bill`: it will come (insurance, tax);
  - `usage`: amount = usage × price + fixed costs (power, gas, water, fuel);
  - `reserve`: only if needed (health insurance excess, repairs). It builds up to one year's amount and then stops;
  - `saving`: goes to a pot;
  - `refund`: money that comes back (tax);
  - `reimbursement`: money from outside for costs that are in the budget, such as charging a work car at home. It has a rate rule: a base price plus a surcharge.

### Who pays what

**Proposed:** each partner's share of the joint costs follows their share of the joint income. The app calculates it in one place, so both partners always see the same number.

## Float

**Proposed.** For each line that is not monthly:

    float = amount × months since last payment ÷ months between payments

A `reserve` line counts what has built up, up to one year's amount. The float is the sum of all lines.

Example: insurance of €600 a year, last paid 9 months ago: €450 must be there.

A 12-month forecast checks the result: with the normal monthly deposits, the bills account may never go below the safety buffer.

### Monthly routine

**Proposed:** on a fixed day the app shows how much to move from the joint account to the bills account:

    joint account − buffer − expected costs until the next deposit

When a non-monthly bill is paid from the joint account, the app shows how much to move back.

### Where does the extra come from?

**Proposed.** Free to spend is split into: budgeted more than it cost (per line), reserves that were not used, money that was there at the start, and a remainder that the app cannot explain. The remainder is always shown.

## What the app must find by itself

**Proposed.** The user enters budgets, balances and statements. The app gives the answers, with the transactions behind each number:

- how much must stay, how much is free to spend, and when the next large bill comes;
- which lines cause the extra money, adding up to the cent, with the unexplained remainder shown;
- a standing transfer that differs from its budget line;
- a bill that is paid from one account while another account also gets money for it;
- a reimbursement that is higher or lower than the cost it covers;
- an expected payment that did not come, or came late;
- a monthly move to the bills account that leaves too little for the bills still to come;
- an amount that changed since the budget was made.

## Usage

**Proposed.** Meter readings and prices are entered as raw numbers with a date. The app shows whether a difference comes from usage or from price.

- Power has separate import and export, each with its own price. Netting solar export against import ends in the Netherlands on 1 January 2027.
- Car costs per kilometre: fuel, tyres, maintenance.
- Power used to charge a car for work is kept apart, with the price that was valid on that date.

## Pots and write-offs

**Proposed.** Each item has a purchase date, price, expected life, resale value and a price category for inflation.

    per month = (expected replacement price − resale value − already saved) ÷ months left

- The replacement price grows with the price index of its category (CBS open data, downloaded; nothing is sent).
- An item that outlives its expected life keeps paying in. That surplus covers items that fail early.
- "Not saved for" is an explicit choice per item. The app shows what the unsaved items would cost.
- The app compares what the pots should hold with the real balance of the savings account.

## Bank statements

**Decided:** the first banks are Knab and ING. **Proposed:** statements are downloaded by hand and dropped in the app. Importing the same file twice changes nothing.

Knab's CSV export (December 2026):

- Separator `;`, decimal comma, dates as `dd-mm-yyyy`. The amount has no sign: `CreditDebet` says `Bijschrijvingen` (in) or `Afschrijvingen` (out).
- Every row has the other party's account number and a unique `Referentie`, which makes a double import easy to spot. Direct debits also have a mandate number and creditor ID.
- Savings accounts have a short number instead of an IBAN.
- There is no balance in the file, so the app asks for the balance on a date.
- One export holds at most 2,000 transactions. The app warns when a file has exactly that many.
- Knab can top up the account from savings by itself. These transfers must be recognised, or they look like income.

Transactions get a budget line in this order:

1. **Transfers** between own accounts are recognised and never count as spending.
2. **Rules** on the other party's account number, the direct debit ID and text.
3. **A local model** picks from the budget lines, with a probability. This comes last.
4. **The user**, when nothing is certain enough. The answer can become a rule.

A model never changes an amount, and the app works fully without one.

**Open:** which model. To be measured on our own labelled transactions: rules only, the local LLM, and a small CPU model that answers multiple-choice questions.

## Storage

**Proposed.** CSV files are the real data. The app reads them into memory and writes them back.

    data/
      accounts.csv      balances.csv      rules.csv
      budget-lines.csv  assets.csv        prices.csv
      meters/<meter>.csv
      transactions/<account>/<year>.csv

- One export button makes an Excel file with **working formulas**, so the budget can go on without the app.
- Every change keeps the previous version of the file.
- **Open:** CSV with a comma and decimal point, or in the Dutch Excel format (semicolon, decimal comma).

## Technology

**Proposed.** .NET with a small web interface, in an unprivileged Proxmox container, only reachable at home. Two users, each with their own login. The container must be in the backup job from the first day.

## Build order

1. **First useful version:** budget with history, shares, Knab import with rules, float and free to spend. The float needs the date of each last payment, and the statements have those dates.
2. Budget against actual, where the extra comes from, and the checks under "What the app must find by itself".
3. Pots, write-offs and usage.
4. ING import and the personal budgets.
5. The local model for what the rules miss.

### When is it right?

- The yearly total of an imported budget is the same as in the file it came from, or each difference is explained.
- Every transaction in a statement is on a budget line, a transfer, or the list of questions. None disappears.
- On a real year of statements, the app finds by itself what a check by hand found. The owner does that comparison outside this repo. The tests in this repo use made-up data with the same situations.
