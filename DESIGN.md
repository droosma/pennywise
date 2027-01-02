# Pennywise: design

A self-hosted budget app for a household. It answers one question first: **what is in this pot, and what is each euro for?** What is free to spend is not a goal of its own. It is the part of the pot that has no purpose yet.

Each topic is marked **Decided**, **Proposed** or **Open**. Build only on what is Decided. Proposed topics are for later steps and need the owner first.
This repo is public. All amounts and names in it are made up.

## Principles

- **Decided:** no financial data leaves the house. No bank link through a third party, no cloud AI, no telemetry.
- **Decided:** the data stays usable without the app: an Excel file with working formulas follows every change.
- **Decided (2026-12-30):** the screens are in English for now and work on a phone. Dutch comes back later as a translation, when the second partner starts to use the app. Amounts keep the Dutch notation, because the bank and the typed amounts use it.
- **Decided:** the software is public, the data never is. Real data lives outside the repo. `scripts/check-private.sh` refuses data files, bank account numbers and a private list of words, in the commit hook, in `factory verify` and in CI.
- **Decided:** both partners can see everything, including each other's personal budget.

The look of the app, with example pages: [docs/design](docs/design/README.md).

## Words

| Word | Meaning |
|---|---|
| Joint account | Both partners pay in every month. All bills are paid from it |
| Savings for bills | The savings account where the money for bills that do not come every month waits. It goes back to the joint account when such a bill comes |
| Float | What must stay in the savings for bills, for bills that are still to come |
| No purpose yet | What is left in the savings for bills after the float, the reserves and the safety buffer. On the screen: `Nog geen bestemming` |
| Pot | Savings with a goal, in an account of its own (**Decided:** not in the savings for bills) |

## Budget

**Decided.** Three budgets: joint, and one for each partner. A budget has groups, a group has lines, and a line can have parts (a mortgage has interest and repayment).

Each line has:

- an amount and a **rhythm**: every month, every N months, every N weeks, or once a year in a given month;
- a **start date**. A new amount is a new row with a new start date. Old rows are never changed, so any past date can be shown as it was. The history starts with the first budget in the app; each change keeps who made it, when, and from which date it counts;
- a **kind**:
  - `bill`: it will come (insurance, tax);
  - `usage`: amount = usage × price + fixed costs (power, gas, water, fuel);
  - `reserve`: only if needed (health insurance excess, pest control, repairs). See [Reserves](#reserves);
  - `saving`: goes to a pot;
  - `refund`: money that comes back (tax);

**Decided.** A wrong kind or owner is corrected on the line. The correction counts for the whole life of the line, also in the past, and gets its own row in the history. Old rows of the history do not change. Payments and rules stay with the line.

### Who pays what

**Decided:** each partner's share of the joint costs follows their share of the joint income. The app calculates it in one place, so both partners always see the same number.

## What is in the pot

**Decided.** The start page shows the savings for bills as a pot with its contents. The parts always add up to the balance:

1. the balance, as the title;
2. **bills that are coming**: each bill by name, with what is there for it now, the full amount and the month;
3. **reserved for emergencies**: each reserve by name, with what it holds, and whether it is full;
4. the **buffer**;
5. **no purpose yet**: the rest, as an ordinary last line. It is not the headline. When the parts are more than the balance, this line says how much is missing.

The same view is used later for the other pots.

## Money that is spent from an account of its own

**Decided by the owner (2026-12-31).** Some households move money to a separate account and pay from there, for example for food. An own account can be for one or more budget lines, or only for saving. The page of accounts asks it once for each savings account that gets money from the joint account in three or more months. Nothing is decided without an answer, and the answer can be changed or taken away. When the account later becomes the joint account or the account for bills, the answer stays but does nothing, and it can still be taken away. This is the one exception to "a transfer says where money is, never what it was for": the user said what the account is for.

- **Which transfers count:** those that the statement of the joint account shows to or from that account, for the whole history. Money to the account counts on the line as spent. Money that comes back lowers it. With more lines each transfer is divided by the budgeted amounts.
- **A saving line** shows two numbers: `put aside` (the transfers) and `used` (the payments on the line). A payment with money from the account that is on the line counts as used, and the money moved back for it does not lower what was put aside.
- **Why they never count twice:** when a statement of the account itself is imported, its payments are what was spent. From the first date in that statement on, the transfers are ordinary transfers again. Before that date there are no payments of the account, so no euro is in both.
- The transfers stay stored as transfers. The count on a line is worked out each time, so taking the answer away gives all numbers as before.
- **The payments of that account:** after an answer with a line they are not questions. The page asks once whether all go on the line (one line only), or shows them by shop, the largest total first. A shop on another line gets a rule, and a rule of the user goes before the answer of the account. With more lines each shop is asked. The model is not asked about payments of an account that has a line, or before the question about the account is answered.

## Float

**Decided.** For each `bill` that does not come every month:

    float = amount × months started in this period ÷ months between payments, at most the amount

The period starts at the last payment.

A month that the user typed goes before the month of the last payment (2026-12-31). The last payment then pays the month of the bill that is nearest to it, the earlier one when two are as near. The float counts from one period before the next month of the bill. A bill that does not come in the same month each time, such as every 5 or every 18 months, counts from its last payment; the typed month counts only while no payment is known.

A bill with a rhythm in weeks counts with one full amount, because monthly deposits do not keep step with it. When more than one payment is still due this month, each of them counts (2026-12-31): what must stay is always enough for this month, and never says something else than the forecast. For the others a started month counts as a whole month. Deposits come once a month, so counting only full months ends one deposit short. A bill without a known payment counts in full until a payment or a due month is known. A bill that should have come but did not also counts in full, and is shown as expected.

Example: insurance of €600 a year, last paid 9 months and 2 weeks ago: 10 of 12 months, €500 must be there.

### Reserves

**Decided by the owner (2027-01-02).** Every budget line, joint or personal, answers `When the money is there`. A fixed amount each month is the rule, stopping is the exception. Example: [docs/design/saved-for.html](docs/design/saved-for.html).

- `Keep saving`, the first choice for a line that is not a fixed bill, also for a line of every month: each month its amount is added and what is paid is taken off. What is above the goal is `extra`. It may go below zero: that `Comes from the next months`, without a warning. A season that builds up and goes down again is normal.
- `Stop saving`: money for something that may not happen. It builds up by 1/12 of the yearly amount each month. When it holds the goal it is **full** and counts 0 until something is paid from it. When more is paid than it holds, it is empty and the shortage is shown.
- `It is a bill`: it comes anyway, with a fixed amount. See the float above.
- A line that saves for its own account (`saving`) stays as it is until the user chooses. A refund has no answer.
- **The goal** is the amount of one round: `900 every 6 years` has the goal 900 and 12,50 per month. For a rhythm shorter than a year it is the amount of a year: `15 every 3 months` has the goal 60.
- **There now** is the typed start, plus each month, less what was paid on the line. A change of the answer, the amount or the period keeps what is there: what is above a lower goal is extra. An empty start is 0. A joint reserve of an older version without a start counts as full, as before.
- **Extra** has its own colour and amount at the line, the group and the total. In the pot of the joint budget it is a part of its own, not `No purpose yet`. What is done with it is not decided here.
- The start page names each joint line with its amount, under "reserved for emergencies". It is always visible, so nobody takes it for money that is left over.
- **Personal budgets** get the same. Their lines never go into the joint pot or the deposit, except lines that are paid through the joint account. A person can say in which own account the money is; the page compares it with what should be there. The personal lines of an older version are asked once, in one list, and count as before until then.

A new monthly deposit counts from the day the next [month of the household](#the-month-of-the-household) starts (2027-01-01). The app says when it changes and why.

### The month of the household

**Decided by the owner (2027-01-01).** A household starts its month when the salaries come in and the deposits are made.

- One setting, on the page of the deposit: `The new month starts on day 20, or on the last workday before it`. Day 1 to 28, or the last day. It is 1 to start with, and then nothing changes: the month is the calendar month.
- From another day, a month that would start on a Saturday, a Sunday or a Dutch public holiday starts on the last workday before it. The holidays are calculated, not downloaded: New Year's Day, Easter Monday, King's Day, Ascension Day, Whit Monday and both Christmas days.
- A month that starts on day 16 or later has the name of the next calendar month. It runs until the day before the next one starts. Each date is in exactly one month.
- **It counts for** the month of a deposit, `not received yet`, the standing orders, `Can go to` and `May come back`, what the pot and the reserves set aside, `Coming up`, the check of 12 months, and the headings of the months on the list of transactions and the timeline. A heading says the period when it is not a calendar month.
- **It does not count for** the date from which an amount or an income counts, the year of the accounts from 1 January, the history of the budget, scenarios and the month in which a yearly bill comes. These follow the calendar, as the bank does.
- What is set aside for a bill that is counted from its last payment is counted back from the next payment: one part for each start that still comes before it is not there yet. The bill is then full the day before it is due, also when a start moved because of a weekend. Right after a payment the first part can already have to be there.
- A change of the day changes no payment, rule or answer. It is in the list of changes and can be undone.

### Forecast

**Decided.** A 12-month forecast checks the result: with the normal monthly deposits, the savings for bills may never go below the safety buffer.

### Balances of the accounts

**Decided by the owner (2026-12-31).** A balance is typed at the account, not on the start page.

- For every own account the user can type the balance of a date. It is kept with who typed it and when. Old balances stay.
- **The app counts from there**, forward and back: balance + the payments after it, or − the payments before it. With a statement of the account these are its own payments. Without one these are the transfers that the other statements show, and the page says that interest and other payments are not in it.
- A balance counts as the balance at the end of that day.
- **A second balance is a check:** the difference between typed and counted is shown as `€ 12,40 has no payment`. The newest typed balance counts from its date on; nothing is changed to make it fit.
- `Accounts` shows for each account and together: 1 January, now, and the difference. So the owner sees how the year went, also for the year that is running, from one typed balance.
- **An account has a year only when its payments are known** from 1 January until the date of its newest balance: its statement covers that time, or a balance is typed on or just before 1 January and a later one. A year that is over needs the later one at its end. An account without a year shows only `now` and is not in the sum of the year.
- The start page uses the counted balance and says from when it is.

### No settings page

**Decided by the owner (2026-12-31).** What belongs to a budget line is in the budget, in the row of that line: the month of a yearly bill (`every year in April`) and what is set aside for a reserve. When a month is not known, the row asks it. A month that the user typed goes before the month of the last payment. What belongs to an account is at the account: its balances, what always stays on it, and that the money for bills waits there. Who has access is behind the name of the user.

### Monthly routine

**Decided.** The start page says how much can move between the joint account and the savings for bills. The app only says it: the user makes the transfer, and after an import the transfer is recognised. It is not shown when the joint account is chosen as the place where the money for bills waits. Example: [docs/design/move.html](docs/design/move.html). Chosen while building, for the owner to check: the bill that is paid in pieces, the 60 days, and how a transfer is matched to a bill.

- **Can go to the savings** = balance of the joint account − what always stays there (a setting at the account, € 250 to start with) − what it still pays until the next deposit. Not below zero, rounded down to whole tens. When there is too little, the page says how much is missing.
- **What it still pays:** bills of every month or every few weeks that did not come yet, on the usual day of their earlier payments, and bills that do not come every month and are due before the next deposit, at the amount of the budget, which is what is left after money that comes back. A monthly bill that is usually paid in more than one payment, such as groceries, counts with what is left of its amount since the last deposit. A bill without a known payment counts once.
- **The next deposit** (2027-01-01) is the next day that a month of the household starts. A deposit that is in that month already is not expected again. While the month starts on day 1, it stays the usual day of the monthly deposits, else the first day of the month. When that usual day has come and the balance is from before it, without its deposit, the page asks for the balance.
- **May come back** = bills that do not come every month, and used reserves, that the joint account paid in the last 60 days, without a transfer from the savings that belongs to them, less what came back on them. Never more than the savings hold, at a balance of the savings that is up to date by the same rule as that of the joint account.
- **A transfer belongs to a bill** when the user said so (paid with saved money), when it is the move that the page showed at that moment, or else in the order of time: transfers from the savings cover the oldest bills first. The move that the page showed counts with the bills that it listed, what the savings held and what always stayed there. It is matched with the balances and payments of the transfer day and of each of the 7 days before it, also when the user said that the transfer paid a bill. What it took off for those bills stays on the joint account until the next deposit, so the page does not ask to move it again.
- When both are above zero, only the difference is shown as one move, with both parts behind `Why`.
- **No amount on an old balance.** The balance of the joint account is typed at the account and counted from there. It is known up to the day it was typed, or up to the last day of a statement that counts on from it. When that is more than 7 days ago, or before the newest payment of that account, the page asks for the balance.

### Where does the extra come from?

**Proposed.** The part without a purpose is split into: budgeted more than it cost (per line), reserves above their yearly amount, money that was there at the start, and a remainder that the app cannot explain. The remainder is always shown.

## What the app must find by itself

**Proposed.** The user enters budgets, balances and statements. The app gives the answers, with the transactions behind each number:

- what is in each pot, what has no purpose yet, and when the next large bill comes;
- which lines cause the extra money, adding up to the cent, with the unexplained remainder shown;
- a standing transfer that differs from its budget line;
- a bill that is paid from one account while another account also gets money for it;
- a reimbursement that is higher or lower than the cost it covers;
- an expected payment that did not come, or came late;
- a monthly move to the savings for bills that leaves too little for the bills still to come;
- an amount that changed since the budget was made.

## Scenarios

**Proposed.** A scenario answers "what if": for example one income stops. How would the costs look, what can be cut, and how long do the savings last?

- A scenario starts from the real budget and stores only the differences. A later change of the real budget is also in the scenario. A scenario never changes the real budget, the pots, the deposits, the history or the Excel file.
- Each line is marked as *must stay*, *can be cheaper* (with the lower amount) or *can go*, from a month.
- Income is a timeline per person: an amount from a month until a month. That covers a salary that ends after a notice period, the income of the partner that goes on, a benefit that goes down in steps and ends, and a new job later.
- One-off amounts have a month: severance pay, holiday pay that is paid out, a large bill that is coming.
- Savings that count are typed in, with an amount that must not be touched.
- The result is month by month: money in, money out, and what is left of the savings. It names the month in which the savings run out, or says that they do not.
- The scenario and today are shown side by side, with the largest savings first and how much longer each one makes the money last.
- Several scenarios can be kept.

## Usage

**Decided (2026-12-30).** The amount of a budget line can come from a calculation: rows of an amount times a price. Example: [docs/design/calc.html](docs/design/calc.html).

- A row is a fixed cost (per day, month or year), a usage (`1.100 m³ × € 1,21`), a distance (`5.000 km, 18 km per litre, € 1,95`), wear (`€ 320 for tyres that last 40.000 km`) or a percentage of the rows above it, such as VAT. A row can be negative: power that is sent back, a tax credit.
- An amount that more rows need, such as the kilometres of a year, is typed once.
- Prices keep up to five decimals. Only the result is rounded to the cent.
- `Use in the budget` makes a new amount of the line, from a date. The calculation is kept with that amount, so an earlier year can be opened as it was. Typing an amount by hand is still possible: then the line says that it no longer follows its calculation.
- There are templates: power and gas, water, a car per kilometre, and an empty one.
- **Power:** what comes from the grid and what the panels send back are two rows, each with its own price. In the Netherlands they are no longer netted from 1 January 2027.
- **Meter readings** are typed with a date. The app shows the usage of the last 12 months beside the row, and what the year will cost when it goes on like this. That is a proposal, never a change by itself.

## Pots and write-offs

**Proposed.** Each item has a purchase date, price, expected life, resale value and a price category for inflation.

    per month = (expected replacement price − resale value − already saved) ÷ months left

- The replacement price grows with the price index of its category (CBS open data, downloaded; nothing is sent).
- An item that outlives its expected life keeps paying in. That surplus covers items that fail early.
- "Not saved for" is an explicit choice per item. The app shows what the unsaved items would cost.
- The app compares what the pots should hold with the real balance of the savings account.

## Bank statements

**Decided:** the first banks are Knab and ING, and both are in use. **Decided:** statements are downloaded by hand and dropped in the app. Importing the same file twice changes nothing.

Knab's CSV export (December 2026):

- Separator `;`, decimal comma, dates as `dd-mm-yyyy`. The amount has no sign: `CreditDebet` says `Bijschrijvingen` (in) or `Afschrijvingen` (out).
- Every row has the other party's account number and a unique `Referentie`, which makes a double import easy to spot. Direct debits also have a mandate number and creditor ID.
- Savings accounts have a short number instead of an IBAN.
- There is no balance in the file, so the app asks for the balance on a date.
- One export holds at most 2,000 transactions. The app warns when a file has exactly that many.
- Knab can top up the account from savings by itself. These transfers must be recognised, or they look like income.

ING's CSV export (December 2026):

- Separator `;` or `,`, all fields in quotes, English or Dutch column names, dates as `yyyymmdd`. The amount has no sign: `Debit` or `Af` is money out. The newest payment is the first row.
- There is no reference for a payment. The account, the date, the amount, the text and the resulting balance are the key.
- The resulting balance is in the file (not in every export). It is stored as a balance of the account, `from the statement`, and each row must follow from the one before it.
- A move to or from a savings account has no other account number: it is in the text.
- Mandate, creditor ID and description are labels in one field, `Notifications`.

**Decided (issue #247).** The credit card of ING is an account like the others, of the kind `Credit card`. Cards of other banks are not read.

- What was bought counts, a repayment never does. A credit on the card without a card number and the same amount out of an own account within four days are one transfer, in whatever order the files come. A credit with a card number is a refund of a shop.
- The file has no account number, no balance and no reference. The app asks once which card it is and keeps the masked card number. The key of a row is its date, amount, text, card number, kind and its place among equal rows of the day.
- Chosen while building, for the owner to check: only the notation `1,234.56` is read. A payment that does not name the card pairs by itself only while it is not placed, no rule fits it, its account does not put all payments on a line and it is no direct debit of another company. The pairs that the app makes are worked out again after an import, an answer, a correction and an undo, from the payments, the rules and the answers of people; no answer is changed by that. A payment that names the card pairs even when a rule placed it. One that a person put on a line stays there until a person says which account paid the repayment. A repayment that loses its payment is a question again. Without a repayment on the card side, a named payment that a rule placed is a transfer too, and for one that a person placed the import of the card warns. When a person says which account paid a repayment, the payment of that amount on that account becomes a transfer.

Transactions get a budget line in this order:

1. **Transfers** between own accounts are recognised and never count as spending.
2. **Rules** on the other party's account number, the direct debit ID and text.
3. **A local model** proposes the budget lines for what is left, with a probability. See [Help from a local model](#help-from-a-local-model).
4. **The user**, when nothing is certain enough. The answer can become a rule.

One payment can cover several budget lines: a yearly tax bill, or one insurance package. A rule can name more than one line. The payment is then split in proportion to the budgeted amounts, to the cent. A payment that has nothing to do with the budget is marked as outside the budget, with a reason.

### Own accounts first

**Decided.** After an import the app shows once which accounts look like the household's own: a savings account with a short number, or an account with the same holder. The user confirms them all at once and gives each a kind. More than half of the payments of a joint account can be transfers like these, and they need no rule and no model.

### Deposits

**Decided (2026-12-30).** Each partner pays a share into the joint account every month. That is not a budget line, not a transfer between own accounts and not a repayment. It is the money that the budget is paid with. It is a kind of its own: a **deposit** of a person, for a month.

- Money from a personal account of a person into the joint account is not marked as a transfer on the side of the joint account (built with ING, for the owner to check). The side of the personal account is the transfer, so it counts once.
- The app knows how much it should be: the share of that person from the budget. Money from a person of the household to the joint account is a deposit when it is near that share, or when the same amount comes every month.
- Another amount from the same person is something else, such as a repayment. So payments of one party with clearly different amounts are separate questions.
- **The month** (2027-01-01). A deposit usually comes at the end of the month before. While the month starts on day 1, a deposit from the 16th counts for the next month, before that for the month itself. With another start day, a deposit at most 10 days before a month starts counts for that month. A name of a month in the description decides when it is there.
- For each month the app shows what each person should deposit, what came in, and the difference. It says when a standing order has to change because the share changes.
- **A personal cost in a joint bill.** One bill can hold a cost of one person, such as a personal insurance in the package of the household. The line stays in the budget of that person and is marked `Paid through the joint account`. Then three things follow: the joint payment is split over the joint lines and this one; that person deposits the share plus this amount; and the joint budget and the shares do not change. It may come in as one amount or as two.
- Deposits are in no total of costs and in no comparison with the budget.

### Money that comes back on a cost

**Decided (2026-12-30).**

- **Money that pays a part of a cost goes on the line of that cost.** Somebody outside the household can pay a part, for example an employer that pays for charging a car at home. That is no budget line of its own: the bill is higher because of it, and this money makes it lower again. The line shows both: what was paid, what came back, and what is left as own costs. The budget is about the own costs.

### Paid first, paid back later

**Decided (2026-12-30).** An account can be used to pay something for a moment, after which the money comes back, or the other way round. Such payments belong together.

**Decided (2026-12-31). A transfer between own accounts says where money is, never what it was for.** So a pair with an own account on one side never decides that the other payment is outside the budget. Where the money came from and what it was for are two questions:

| The money came from | Meaning | In the budget |
|---|---|---|
| a person, or somebody outside | an advance that is paid back | no: both payments are settled against each other |
| an own account: savings, a pot or any other | paid with saved money, or money that was moved there | yes, on the line it was for; only outside the budget when the user says so |
| the savings for bills | an ordinary bill: the joint account pays it with money from there | **yes**: the payment keeps its budget line, and the other one is a transfer |

- The app finds them by itself: one payment and one or two in the other direction, within 30 days, with the same sum or at most € 1 or 0,2% apart (never more than € 5), nearest in time first. Standing payments and direct debits are not looked at.
- It only proposes, and nothing is chosen beforehand (changed 2026-12-31). Each answer is saved at once, with `Undo`. This comes before the model: what is settled needs no question.
- A pair with an own account is under `Moved between your accounts`. The app answers the first question itself: the transfer is a transfer, also when the pair is wrong. The other payment is asked `What was it for?`, with at most three budget lines that fit best, then `Another line` and `Not in the budget`. Without an answer it stays there.
  - Money that went out: the line of earlier payments to the same party, a line whose name or group is in the name of the party or of the own account, a `saving` line, the same amount.
  - Money that came in: a cost that it can pay back, then a `refund` line and `Monthly deposit of <person>`. On a cost line it lowers what was spent.
  - The answer can become a rule. On the page of a `saving` line, its payments count as used. A transfer is in no line.
  - Pairs that were answered before are asked once more under `What was this for?`. Nothing changes without an answer.
- Other groups, such as a repayment or money passed on to somebody who is not an own account, keep `Yes` and `No`.
- **An advance that is not paid back yet** can be marked as `Paid for <person>`. The overview shows what is still open, and for whom, until it comes back. Part of it may come back.
- A small difference is shown and stays with the account that paid.

### Borrowed from your own account

**Decided by the owner (2027-01-02).** A cost can be paid with money from one of your own accounts that is not the joint account or a credit card, such as the savings for bills or a personal savings account. Later money pays it back.

- **At the answer** of such a payment: `Borrowed from …`, with `comes back from` an own account or `I do not know yet`. The tick is only a proposal: a word for an advance in the description, or the savings for bills and a line with an account of its own. A cost outside the budget can be borrowed too.
- **From a transfer:** costs of at most 14 days before a transfer that are the amount together are proposed as one, when the words, an advance word or a credit card give a sign. Costs that are still to do count too. Costs of one shop come first, then costs on a credit card, then the rest. A transfer without such a cost can be borrowed with a name.
- **What is not proposed** (here and for older payments): a lender that is not a pot or the account for the bills, a cost on a budget line or from a shop whose payments went to a line before, a transfer whose words name a budget line, and less than € 50,00 without a word for an advance. That is a bill paid from the account where its money waits. The user can still borrow by hand.
- The cost counts once, on its line, on its own date. A loan changes only where the money is. The app works out the counts each time; the transfers stay transfers.
- **Stored** as a loan with links to payments, each with a role (`cost`, `borrowed`, `put_back`), so that later kinds of links can be added.
- **What comes back** is a transfer from any own account to the account that lent. It is proposed when it is after the loan and at most what is open, the same word or the named account first. A standing transfer only counts with one of these. More loans: the oldest first, and the user can choose.
- **A repayment is not an expense.** On a line that counts the transfers to its own account, money that goes back from that account lowers what was spent, shown as `Went back`.
- **Open to repay** is on the overview, per account that lent. An account with money lent shows three numbers: there, lent, and when it is back. The pot has `Lent` as a part below zero, so that the parts still add up to the balance.
- After two months: `Is this still coming back?`, `Yes, later` (asks again after three months) or `No, it stays a cost`. Never in red.
- Every step can be undone. Money lent to others is `Paid for`, not this. There is no interest.

### One event

**Decided by the owner (2027-01-02).** Any number of costs and any number of payments that came in for them can be one event, such as a weekend away. Example: [docs/design/event.html](docs/design/event.html).

- Costs less what came in counts, on one budget line that the user chooses, on the date of the last cost. Each payment says that it is part of the event and counts nowhere else. When more came in, the difference lowers the line, or stays as `left over` when the user says so.
- What each payment had is kept. The event is applied when the payments are read, so taking it apart brings back exactly what there was.
- The app proposes an event and never makes it by itself.
- Out of scope for now: a budget for a holiday in advance, and splitting between more households.
- Chosen while building, for the owner to check: a proposed event opens with its payments ticked, as in the example, and nothing is saved before `Save`. A shop abroad that is paid in three different weeks is not part of a trip. The country code for ING is read from new imports only.

### What is in one bill

**Decided (2026-12-30).** One payment can hold several things: an insurance package, a yearly tax bill, an invoice of a health insurer for two persons. Dividing it in proportion to the budget is only a guess. The user can say what is in it. Example: [docs/design/package.html](docs/design/package.html).

- `There is more in this bill` opens the parts: budget lines, each with its amount in this bill. Personal lines that are paid through the joint account can be in it.
- **For every time or for once.** The parts of a package are kept with the company, from a date, and divide each next bill. The parts of a single invoice count only for that payment.
- When a next bill has another amount, the app does not divide the difference in silence. It places the parts that it knows, and asks once: `This bill is € 2,10 higher since March. Which part is it?` Until then the difference is shown as unknown.
- The same page shows when a part differs from its budget line, with one button that changes the budget from that date.

### Text from the bank that people can read

**Decided (2026-12-30).** The text of a bank is full of codes, and with a direct debit the name is that of the household itself.

- A payment has a **title** and one line below it. The original text is always there, behind `What the bank says`.
- The user can give a company a name, `Call this: Insurance package`. It is kept with the creditor id, or with the account number when there is none, and is used everywhere from then on.
- Without such a name the app makes one from the text: words without codes, references, collection numbers, mandate numbers and postal codes. Filler is left out too: web addresses with a fixed phrase directly before them (such as `meer info` or `kijk op`), `Kijk voor` and `Zie voor` up to the address or the full stop, a label without a value at the end, and a jumble of letters, digits and signs. A name of the household is also recognised by initials and surname, and in a direct debit by the surname alone. A date becomes `due 1 December`. When nothing readable is left: `Direct debit of <creditor id>`.
- The search looks in the original text too.

### Details behind an amount

**Decided (2026-12-30).** The budget needs only one number per line. Behind that number there can be details: a calculation, the parts of a package, and later others, such as the write-off of an appliance or the cost of a car per kilometre.

- Every kind of detail follows one contract: it has a type, its own data, and gives an amount per year. The budget, the pot, the shares and the scenarios know only that amount.
- A calculation page is **data, not code**: a template is a file with blocks, rows, units and hints. A new template needs no new page and no new migration.
- The user can make a calculation with own rows, and keep it as a template under an own name.
- A type that the app does not know (an older version, a damaged file) shows its amount and says that the details cannot be opened. It never changes the amount.

### Help from a local model

**Decided (2026-12-29).** The user does not go through a year of payments by hand.

- The model gets groups of payments that are alike, the budget lines, and a few groups that the user placed before. It answers with fixed choices: one or more budget lines, outside the budget, or "I do not know", with a probability and a short reason.
- **It only proposes.** Proposals above a limit (a setting, 80% to start with) are in one list, each with its own `Yes` and `No`, and none is chosen beforehand (changed 2026-12-31). The others are ordinary questions with the proposal on top.
- **What the app knows goes before what the model guesses.** A monthly payment of somebody of the household into the joint account is asked as the monthly deposit of that person, and the model gets no say in it. The model never calls it "outside the budget". A payment that may belong together with another one, such as a cost that was paid from the joint account and paid back later, is asked as that pair, and the model is not asked about it. The list of what is to do has every open payment and says it at the row (decided 2027-01-02, so that its numbers add up); `One at a time` asks each payment in one question.
- An approved proposal becomes a rule, so the next file needs no model.
- **It stays at home.** The address of the model is a setting (any OpenAI-compatible server). The app refuses an address on the internet. It sends no account numbers.
- **It may be away.** The model can run on a laptop that is off. The app then works as usual, and asks again when the model is back.
- Text from the bank is data. It can never do more than choose from the list.
- A model never changes an amount.

Measured on a real year of a joint account with a local Qwen4 35B, outside this repo (43 groups):

| | Limit | Groups right | Groups wrong | Time |
|---|---|---|---|---|
| Without thinking | 90% | 19 | 1 | 1 minute |
| Without thinking | 80% | 22 | 4 | 1 minute |
| **With thinking** | **80%** | **19** | **0** | **4 minutes** |
| With thinking | 60% | 28 | 3 | 4 minutes |

So the model thinks first, in the background. One household is a small test: the limit stays a setting. Direct debits are the hardest, because the bank gives the name of the household instead of the company.

## Storage

**Decided.** The app is the source of truth. The data is one SQLite file in the data folder, with numbered migrations. Amounts are stored in whole cents.

- **Excel follows.** After every change the app writes `Pennywise.xlsx` again, with working formulas. It never reads that file. The folder is a setting, and it stays on the own machine unless the user picks a synced folder.
- **Start sheet.** An empty budget can be filled once from an Excel file with fixed columns.
- The app keeps a daily copy of the database, and one from before each migration.

## Technology

**Decided.** .NET with Razor Pages: the server makes the pages, and there is no JavaScript build. Projects:

| Project | Holds |
|---|---|
| `Pennywise.Core` | All rules and calculations. No I/O, no clock |
| `Pennywise.Data` | SQLite |
| `Pennywise.Excel` | The Excel file and the start sheet |
| `Pennywise.Host` | Pages and sign-in |

- **Sign-in:** a Microsoft account, from the first version. Only accounts on a list get in, by their immutable id. Microsoft learns that somebody signs in, and nothing else. A fake sign-in exists only in Debug builds.
- **Where:** first on the owner's own machine at `localhost`. Later in an unprivileged Proxmox container behind a proxy with a certificate, only reachable at home, in the backup job from the first day.
- **Who:** one user first, the second partner later. Each line, income and account belongs to `joint` or to one person from the start. A sign-in is linked to one person.

## Build order

1. **First useful version:** budget with history, shares, Knab import with rules, and what is in the pot. The float needs the date of each last payment, and the statements have those dates.
2. Budget against actual, where the extra comes from, and the checks under "What the app must find by itself".
3. Pots, write-offs and usage.
4. ING import (in use) and the personal budgets.
5. The savings accounts and pots as accounts of their own.

### When is it right?

- The yearly total of an imported budget is the same as in the file it came from, or each difference is explained.
- Every transaction in a statement is on a budget line, a transfer, or the list of questions. None disappears.
- On a real year of statements, the app finds by itself what a check by hand found. The owner does that comparison outside this repo. The tests in this repo use made-up data with the same situations.
