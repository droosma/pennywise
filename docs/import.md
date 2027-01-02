# Import and rules

This page is about the files of Knab, ING and an ING credit card, what happens to each payment in it, what to do after an import, rules, splits and corrections.

You find these pages through the menu item `Transactions` (`/transacties`). The number after it is the number of payments that are still to do. A payment that is in [What belongs together](#deposits) or in the proposals of a model is not a question, but it is still to do, so it is part of this number. `Overview` names these places too.

## Banks

Pennywise reads the CSV export of a Knab payment account, of an ING payment account and of an ING credit card. It does not connect to a bank. You download the file and give it to Pennywise. It recognises the bank by the first line of the file, not by the name of the file. You can drop files of Knab and of ING together.

## Get the file at Knab

In Mijn Knab, open the payment account and the tab `Zoeken en downloaden`. Select the period, select `Zoeken`, and then download the selection as CSV. These names come from public guides and Knab can change them.

One export of Knab holds at most 2,000 payments. When a file has 2,000 rows or more, Pennywise imports it and warns that payments can be missing (`Payments may be missing`). Then also download a shorter period and import that file.

## Get the file at ING

In Mijn ING, open the payment account, select the period, and download the payments as CSV. Pennywise reads the file with English and with Dutch column names, with `;` or `,` between the fields. It also reads a file without the columns `Resulting balance` and `Tag` (`Saldo na mutatie`, `Tag`). ING can change these names.

- **Description.** Pennywise takes the text after `Description:` (`Omschrijving:`) in `Notifications`. A mandate ID and a creditor ID are read from the same text.
- **The same payment.** ING gives no reference for a payment. Pennywise knows a payment by its account, date, amount, text and resulting balance. Two payments that look the same are both stored. A file that you import twice, or two files that overlap, stores each payment once.
- **Balance.** The resulting balance of the newest day becomes a balance of the account, shown as `from the statement`, so you do not type it. A file that you download during a day holds only a part of that day. A later file with the whole day and the column `Resulting balance` saves the new balance of that day. A file without that column adds the other payments, but the earlier balance of that day stays. Remove that balance and type the correct one. Pennywise checks that each row follows from the row before it. When one does not, it names the line and saves nothing of the file. Download the file without a search or a filter.
- **Savings at ING.** A move to or from a savings account has its number only in the text, such as `To Oranje spaarrekening A00000000`. That number is the other account, so you can mark the savings account as your own.
- **Card payments.** The title is the name of the shop, without the place. When the file does not show where the place starts, a part of a long place name can stay.

## Get the file of an ING credit card

Download the payments of the card as CSV at ING. The first line of the file is `Date;Name / Description;Transaction type;Debit/credit;Amount (EUR);Notifications;Card number`, or the same names in Dutch. Pennywise does not read cards of other banks.

- **Notation.** The date is `2026-12-30` and the amount has a point before the cents: `1,234.56`. This differs from the export of an ING account. When one amount has another notation, Pennywise names the row and saves nothing of the file.
- **Which card.** The file has no account number and no balance. The first time, Pennywise asks `Which card is this?`: a new account of the kind `Credit card`, or one that you have. It keeps the masked card number, such as `1234 **** **** 5678`, and does not ask again. A file with two cards of one account is one account. A file with only repayments has no card number, so Pennywise asks each time.
- **Number of the card account.** When the name of the file holds a number of twelve digits, Pennywise offers it as the number of the account. Check it. Without a number, the account gets the card number with `X` for the hidden digits.
- **Purchases** are questions like all other payments. The lines of the person of the card come first. A purchase in another currency has the amount in euro, and the original is in `What the bank says`.
- **Refunds.** A credit with a card number is money that a shop gives back. A rule of the shop puts it on the line of the shop. Without a rule it is a question, with that line first.
- **Repayments** never count on a budget line. A credit on the card without a card number, and the same amount that leaves an own account at most 4 days before or after it, are one transfer between own accounts. This works in either order of the two files. A direct debit of another company is not taken for it (`Incasso ING creditcard` is not of another company), and a payment without the number of the card that a rule fits stays with that rule. The same counts for an account whose payments all go on one budget line: a payment of it without the number of the card stays on that line. Pennywise then asks about the repayment. A payment that names the card is a transfer also then.
- **The account side.** A payment of an own account that has the number of the card account as the other account or in its text, or `Incasso ING creditcard` when you have one card, is a transfer by itself, also before you import the file of the card. When a rule put such a payment on a budget line before, the import of the card makes it a transfer and says so. When an answer put it there, it stays there. It becomes a transfer when you say on the repayment which account paid it. While the file of the card has no repayment for it, the import of the card warns that the purchases may count twice, and links to the payment.
- **A repayment without a partner** is a question: `Is this a repayment of the card?`. Select the account that paid it, or give another answer. The same amount that left that account at most 4 days before or after then becomes a transfer too, also when a rule or an answer put it on a budget line. The page says so. `Undo` of the answer places that payment as before.
- **One partner.** A repayment has one payment of an own account with it. A payment that names the card goes before one that does not. Then the smallest difference in days decides, and then the date.
- **Pairs are worked out again.** After an import, an answer, a correction or `Undo`, Pennywise pairs all repayments again from your files and your answers, so the order of the files does not matter. An answer of yours stays. A payment that loses its partner goes where its rule puts it, and without a rule it is a question. A repayment that loses its partner is a question again. The page says so.
- **Balance.** Type the balance of the card at the account. What you owe is below zero.
- **The same payment.** Pennywise knows a row by its date, amount, text, card number and kind, and by its place among equal rows of that day. Two files that overlap store each payment once.

## Import files

Select `Import a file` on the page `Transactions` (`/transacties/inlezen`). Drop the files anywhere on that page, or click the box and choose them. The import starts by itself and shows one line for each file while it runs. A file that you drop or choose while an import runs is not imported. The page names it, and you can import it after the result shows. A file that does not end in `.csv` is named and left out. Without script, choose the files and select `Import`.

You can import at most 20 files at once, each at most 10 MB. Pennywise stores the payments and the name of each file that added payments, not the file itself. [`samples/knab.csv`](../samples/knab.csv) is a made-up example.

Pennywise reads the files in the order of their first date. It saves or refuses each file on its own, so one wrong file does not stop the others. Each payment is stored once, also when you choose the same file twice or when two files overlap.

The result has one row for each file, with the name of the account and the last four digits of its number, the period, the number of new payments and one of these:

| Status | Meaning |
|---|---|
| `Done` | Payments are added |
| `Nothing new` | Pennywise knows all payments already |
| `Not saved` | Nothing of the file is stored. The row gives the reason and the name of the file |

`Details` in a row shows [what happens to each row](#what-happens-to-each-row). Below the files is one button for the next step, for all files together.

Pennywise stores all of a file or nothing of it. It stores nothing of a file when:

- the file is larger than 10 MB;
- a column of the export is missing;
- the file is not an export of Knab, of ING or of an ING credit card;
- an amount in the file of a card has another notation than `1,234.56`;
- a resulting balance in a file of ING does not follow from the row before it;
- a row cannot be read, for example because of a wrong date or amount, or a currency other than EUR. The page names each such row;
- the file has no payments.

A drop of a file on another page of Pennywise does nothing.

### A new account

When a file is of an account that Pennywise does not know, it stores nothing of that file yet and asks for a name (`Name`), a kind (`Kind`) and whose it is (`Whose`). The other files are saved. Fill these in and choose that file again. Files that you drop or choose before these fields are filled in are added to the ones that wait.

| Kind | Meaning |
|---|---|
| `Joint account` | Both partners pay in. It pays all bills |
| `Savings for bills` | The money for bills that do not come every month waits here. The joint account pays them |
| `Savings account` | Savings |
| `Personal account` | The account of one person |
| `Credit card` | A credit card. It can belong to a person |

## After an import

Do the open work in this order. Each step leaves less for the next one. The result of an import shows the number for each step.

1. **[Own accounts](#own-accounts).** Confirm the accounts that look like your own (`Confirm own accounts`). Their transfers then need no answer.
2. **What belongs together.** Check the payments that were paid back and the deposits (`Belongs together`).
3. **Proposals.** Only with a [local model](model.md). Answer the proposals that are sure enough, one by one (`Proposals to approve`).
4. **[Questions](#questions).** Answer the rest (`Other questions`).

The model works in the background, so just after an import there can be fewer proposals than later. While it works, the pages say `Model: busy`. Open `To do` again to see the new proposals. You do not have to wait: an answer of yours wins over an answer of the model that comes later.

## Own accounts

A payment to or from one of your own accounts is a transfer. It does not count as spending, and you do not need a rule for it. The one exception is money from a personal account that comes in on the joint account: see [Deposits](#deposits).

Add your other accounts on `Own accounts` (`/transacties/rekeningen`), also each savings account, with the number that your bank uses for it, such as the short number at Knab or `A00000000` at ING. When you add an account, Pennywise places the open payments again. Payments that are already placed stay where they are.

The page has one row for each account. Open a row to change the name, the kind and the owner. The number does not change. Select `This is not my account` to remove an account. Pennywise first says how many payments become a question again, and which of your rules are removed. You cannot remove an account with an imported statement or a typed balance, also when that balance was removed later. For the balances see [accounts.md](accounts.md).

On the same page, under `Where does the money for bills wait?`, choose the savings account that holds the money for bills that do not come every month. Only one account can have the kind `Savings for bills`. A household with one account can choose the joint account.

The list `Not my accounts` shows each account that you did not tick. Select `It is mine after all` to add it.

### Confirm the accounts that Pennywise finds

After an import, Pennywise can see that an account looks like your own, for example a savings account with a short number. The import result and the list `To do` then link to `Own accounts` (`/transacties/eigen-rekeningen`). Check the name, the kind and the owner of each account, untick what is not yours, and select `Save`. Payments to and from the ticked accounts that are not placed yet become transfers. Pennywise does not offer an unticked account again. You find it on `Own accounts`, under `Not my accounts`. Pennywise does not offer the bank itself, or an account that only sent money by iDEAL.

A question about one account also has a link to this page, with `Also an own account`.

### An account that you pay from

Some households move money to a separate account and pay from there, for example for food. Pennywise does not read that from a statement of the joint account, which only shows the transfers. Say what the account is for, and its transfers count on the budget line.

The page `Own accounts` asks `What is this account for?` once for each savings account that got money from the joint account in three or more months. For another account, open its row and select `What is this account for?`. The lines that fit the name of the account are on top, the others under `Another line`.

- Tick one or more lines and select `Save`. It saves at once, with `Undo`. `What would change?` first shows how many transfers, and how much, will count; then nothing is saved until you select `Yes, count them`.
- `Only for saving` changes nothing in the budget, and the question does not come back.

The answer counts for the whole history. Money to the account is spent on the line, and money that comes back lowers it. With more lines, each transfer is divided by the budgeted amounts. A `Saving` line shows `Put aside` and `Used` as two numbers. `Undo` takes the answer back. To change it later, open the row of the account: `Change what it is for`, or `Take the answer away`.

### When you import the statement of that account

The payments in the statement are then what was spent. From the first date in it, the transfers are ordinary transfers again, so nothing counts twice. The page of the account and the page of the line say from which date.

The payments of the account are not questions. The page asks `310 payments of Food account are not placed yet. Put them all on Food?`:

- `Yes, all` places them. A payment in a later file then goes to the line by itself, unless a rule of yours says something else. `Undo` takes it back.
- `No` places nothing. The payments become ordinary questions.
- `Look at them first` shows them by shop, the largest total first. Answer a shop with `Yes`, `Another line` or `Not in the budget`, and then the rest with `Yes, all the rest`. An answer other than the line of the account makes a rule for that shop.

When the account is for more lines, Pennywise does not divide the payments: it asks each shop.

The [local model](model.md) is not asked about payments of an account that is for a line, or about payments of an account before you answer the question.

## What happens to each row

`Details` in the result of an import counts the rows of a file. `New`, `Already known` and `Errors` add up to the rows in the file.

| Count | What it holds |
|---|---|
| `New` | The payments that Pennywise stores now. The next four counts add up to it |
| `On budget lines` | New payments that a rule put on budget lines |
| `Transfers` | New transfers between own accounts |
| `Outside the budget` | New payments that a rule put outside the budget, with the reason |
| `Questions` | New payments that wait for your answer, on `To do` |
| `Waiting for one answer about an own account` | New payments of an account that is for a budget line, before you said whether they all go there. Only shown when there are some |
| `Already known` | Rows that are already stored. You can import a file twice, or two files that overlap |
| `Errors` | Rows with the reference of a stored payment but another date, amount or other account. Pennywise does not store them |

When there are more than 7 days between the period of the file and the period that is already stored for the account, the page warns about the gap (`There is a gap between the files`). Download that period at your bank and import it too.

Pennywise keeps each payment as it was imported. You can change where it belongs, but not the payment.

## Names and words of a payment

A page shows a payment with a title and one line below it. The title is the name of the other party. When the bank gives a name of your household, as with many direct debits, the title is made from the words of the description, and without words it is `Direct debit of` and the creditor ID. References, mandate numbers, other long numbers and postal codes are left out, and a due date reads as `due 1 December`.

`What the bank says`, next to the payment, shows the original text with all its numbers.

### A name of your own

At a question, or on the page of one payment, select `Call this` to give a company your own name, such as `Insurance package`. That name is then the title everywhere, the search finds it, and a local model gets it as the name of the other party.

Pennywise keeps the name with the creditor ID, or with the account number when there is no creditor ID. It looks for a name in this order:

1. the name of the creditor ID or account number of the payment;
2. for a payment with a creditor ID, the name of its account;
3. for a payment without a creditor ID, such as a refund, the name of the creditor ID when its account has exactly one.

`Save name` changes only the name of this payment's creditor ID or account number. An empty name takes that one away.

## Deposits

A deposit is money of one person that comes in on the joint account, for one month. When it comes from an own account of the kind `Personal account`, the joint side is not a transfer: it is asked as a deposit, or as a question. The side of the personal account is a transfer. So it counts once. Payments of a personal account are never asked as deposits, and the lines of that person are offered first.

Pennywise knows the person:

- from an account that you said is of that person;
- from the first name in the name of the other party;
- from initials with a surname, such as `Hr H Voorbeeld` or `Mw. H.A. Voorbeeld - Ander`. The surname must be that of the sign-in of a person or of a holder of an own account, and the first initial must fit exactly one person. A double surname fits on each of its two parts, and a name of a couple is read person by person.

It is a deposit when the amount is at most 10% from the share of that month, or when the person pays three months in a row amounts that differ at most 10% from each other. A payment also counts when it fits the costs of the person that are [paid through the joint account](budget.md#paid-through-the-joint-account).

After an import, `Do these belong together?` (`/transacties/samen`) has one row for each person under `Monthly deposit`, with the number of months and the amount. `Yes, all 12` places all months, `No` makes them questions, and Pennywise does not propose them again. Under `Answer for each month` you answer one month alone, and `Undo` beside a month takes back only that month. When somebody else answered a month first, your answer for that month or for all months saves nothing and the page says so.

A question about money of a person of the household that comes in on the joint account has `Monthly deposit of <person>` on top, under `Fits best`, and `Paid back` below it. When more persons fit, it offers each of them. Your answer also tells Pennywise whose account it is. With `Do this by itself next time`, Pennywise makes a rule for amounts near this one.

## Payments that belong together

The same page asks about money that was paid back or passed on. Nothing is chosen beforehand. Select `Yes` or `No` for each group. The answer is saved at once and stays on the page with `Undo` until you open the page again. `No` makes the payments questions. When somebody else answered a group first, the page says so and changes nothing.

### Money moved between your accounts

A transfer between your own accounts says where money is, never what it was for. Under `Moved between your accounts`, Pennywise shows a payment beside the transfer that goes with it, for example a vet and the same amount from your savings, or money from an employer that you moved to your savings the next days. There is no `Yes` or `No`. You answer `What was it for?` with one button:

- one of at most three budget lines that fit best, or any line under `Another line` (type to find it);
- `Monthly deposit of <person>`, for money that came in on the joint account;
- `Not in the budget`.

With a budget line, the payment counts on that line like any other payment, and money that came in lowers what was spent on it. The transfer is in no line. The page of the payment says `Paid with money from <account>` or `Moved to <account>`. With `Do this by itself next time`, the next payment to this party gets the line. `Undo` takes back the answer. Without an answer, the payment stays on this page and is not outside the budget.

If you answered such a pair before, with `Yes`, the page asks once more under `What was this for?`. `Not in the budget` keeps it as it is. Nothing changes until you answer.

Money from the savings account for bills that pays a bill works as before: the bill is an ordinary question.

A payment of one of these groups is not a question until you answer the group. When you open a payment of a group with `Yes` and `No` as a question, the group is on top with both buttons. When you open a payment under `Moved between your accounts` as a question, the page only says that the money moved between your accounts, with a link to this page (`/transacties/samen`).

Bills that were paid with money from the savings account for bills are one closed line at the end. They need no answer.

## One event

A weekend away is often paid from the account for groceries, and the persons of the household put in money for it. Make one event of these payments. Then only the rest counts in the budget.

- **Make one:** tick the payments in `Transactions`, also on the filter `To do`, and select `One event…`. Give it a name, choose the budget line for the rest and select `Save`.
- **What counts:** the costs less what came in, on that one line, on the date of the last cost. Each payment of the event says `part of` and the name, and counts nowhere else. The balances of the accounts do not change.
- **More came in than it cost:** the difference makes the line lower. Tick `keep it as left over` to leave the line as it is.
- **Add or remove payments:** the page of the event shows the payments of the same accounts from 7 days before the first one until 14 days after the last one. The likely ones are on top. Tick or untick, and select `Save`. A payment that is on a budget line already shows that line.
- **Take it apart:** each payment then has what it had before. `Undo` is offered after each change.
- A monthly deposit, a repayment of a card, money moved to your own account and a payment that belongs together with another one cannot be in an event. The page says why.

Pennywise proposes an event on `Do these belong together?`, and never makes one by itself. It proposes a trip after at least four card payments abroad on following days, with at most 3 days between two, or for a word such as `weekend`, `vakantie` or `hotel` with money from a person of the household near it. Money counts as put in when it came to an account that paid for the trip, from a person with a budget, an income or an account here. A shop abroad that you pay in three weeks or more is not a trip. A later payment near an event is proposed for that event. `No` is kept.

A card payment abroad is known by the country code in the text of the bank. Knab writes two letters before the date, such as `DE 28-09-2026 17:32`. It calls some terminals abroad `Online betaling`: such a payment is part of a trip only when other card payments in the same country are, because a web shop abroad looks the same. For ING, Pennywise keeps that code from this version on. Payments that were imported before do not have it.

The page of the budget line shows one row for the event, which opens to its payments. `More filters` can show the payments of one event.

## Questions

A payment that is not a transfer and that no rule places is a question. Payments that look alike are one question: the same other account, creditor ID and mandate, and the same direction (money in or out). Without those three, the name of the other party or else the description decides. Numbers of four digits or more do not count. Payments of one shop are one question (see [The same shop](#the-same-shop)). For other parties, payments with clearly different amounts are separate questions: a question holds the amounts that are at most 25% from the middle one. Direct debits stay one question. The question with the largest total is at the top.

Each question has three answers:

| Answer | Then |
|---|---|
| A budget line | Press the line. A line that stopped on or before the date of the latest payment is not in the list |
| `Transfer to or from an own account` | Select the account |
| `Outside the budget` | Type a reason |

A press on a budget line saves at once and places all payments of the question. `Undo` takes it back. For a transfer or a reason outside the budget, give the answer and select `Save and next`. The box `Do this by itself next time` stands beside `Fits best`. The bar at the bottom shows after `More lines`, or when an answer is not saved.

### The same shop

A card payment has the number of the branch and the terminal in the name of the shop. For a payment without an account number of the other party, Pennywise reads the shop: the name without the prefix of a payment service (such as `CCV*`, `SumUp *` or `Zettle_*`), without those numbers (also a single digit at the end of the name), without a country code, and without the place when a country code or a branch number shows which words are the place. Two names are also the same shop when one is the start of the other at a whole word, unless that word is ordinary, such as `restaurant` or `bakery`. When in doubt, they are different shops.

All open payments of a shop are one question and one row, such as `Greenmarket, 5 payments, 3 branches`. A rule from the answer fits each branch. A rule that you have for one branch goes first. The number of branches does not count terminals or payment services.

When you answer with `Do this by itself next time` and another rule would place an answered payment somewhere else:

- A rule that fits only the payments of your answer is replaced by the new rule.
- A rule that also fits other payments stays. The new rule then fits only the exact name (or, without a name, the description) that you answered, and goes before the other rules. So other branches go where they went before.

`Undo` brings a replaced rule back.

### Suggestions

A row of `To do` can have a button with a budget line, and the reason:

- `49 of 49 times`: the same shop, or the same other party, was on that line at least two times and at least 80% of the times.
- `almost everything of this account`: at least ten payments, and at least 80% of the placed payments of that account, are on that line. This is only for money that you pay. When the payments of a row are from more accounts, each account must have the same line.

One press places the payments of the row on the line. It makes no rule. `Accept suggestions`, above the list, first shows what goes where. Remove the tick from what you do not want, then select `Accept these`. `Undo` takes all of them back. Nothing is placed without a press. A payment with such a suggestion is not in the proposals of the model.

The suggestion is also first under `Fits best`, and the timeline shows it at the payment. A party that was on different lines gets no button, but its lines are first under `Fits best`.

### Choose a budget line

`Fits best` has at most three large buttons. Below them are a search field, the tabs `Joint`, one for each person and `Not in the budget`, and all lines of the open tab by group. The tab of the person is open when the payment is from or to that person, or when an earlier payment of the same party went to a line of that person. Else `Joint` is open, or the first tab with lines when `Joint` has none. The search looks in all tabs, and `Enter` takes the first result. A line with parts is one button, such as `Mortgage, all 2 parts`. The small arrow beside it shows the parts.

Without script, all tabs are on the page below each other and there is no search field. The same choice is used on the page of a payment, on `What is in this bill?` and in the filter of `Transactions`.

### What is to do

There is one list of what is still to do: `Transactions`, filter `To do` (`/transacties?toon=te-doen`). The menu item `Transactions` has the number of payments that are still to do, and opens this list when there are any. The chip `To do` and the start page give the same number. An old address of the list of questions goes to this list, with its search and its account.

Above the list are small chips for what is answered on a page of its own: `Belong together`, an own account that is for a budget line, and `Proposals`. Their payments are part of the number.

Payments that look alike are one row with the name, the period, the number of payments and the total. A click opens the payments in it. The button `Open` in it shows the one question. The button `One at a time` starts with the first question, and `All in a list` there goes back to the same row. The chip `Most payments first` or `Newest first` changes the order, and Pennywise remembers it. A search field, `More filters` and a chip for each account limit the list. `Joint` and the name of each person limit it to the accounts of that person, each with its number, and then only those accounts have a chip. A second click shows everything again. Here it is about whose account a payment is on, because an open payment has no budget line yet; in the other lists these chips are about whose budget line it is. `One at a time` asks the questions of the chosen person or account first, and then the others. A bill with a part that is not known yet always comes above them.

### Tick several payments

Every list of transactions has a tick on each row, also in the other filters and on the page of a budget line.

1. Tick rows. A click on a tick ticks the row, and a click on the row opens it. Space on a row with the focus ticks it. A click with Shift sets a range. A group has a tick for all its payments, a month has one for its rows, and `Tick all` is above the list. No row is ticked before you do it.
2. In the bar at the bottom, type a part of the name, the group or the person of a budget line. Then choose a result. You can also choose one of the two suggested lines or `Not in the budget`.

The choice saves at once. A line with parts is one result, and the budgeted amounts divide each payment over the parts.

A payment that already has a line moves to the new line. The bar says how many do. A divided payment, a transfer, a settled payment and a deposit keep what they have. The bar says how many are left out.

With `Do this by itself next time`, Pennywise makes a rule for each group that is ticked as a whole and has more payments of one company. When you set the tick yourself, each ticked payment with something to make a rule from gets one. Remove the tick to make no rules.

A payment that changed in another window is left out, and the message names it. When a ticked group got more payments since the page was opened, nothing is saved. `Undo` gives each payment back exactly what it had, and takes away the rules of this save.

Without script, tick the rows, choose a line in the list and select `Save`.

### Proposals of a model

With a [local model](model.md), a question can have a proposal:

- A proposal with a chance of `Model__Limit` or more is on the page `Proposals from your own model` (`/transacties/voorstellen`). The list `To do` links to it. Answer each proposal with `Yes`, `No` or `Something else`. See [model.md](model.md).
- A lower proposal is filled in on the question, with the name of the model, the chance and the reason. Change it if it is wrong, and select `Save`.

The model never places a payment by itself and never changes an amount.

### Splits

One payment can cover more than one budget line, for example one bill for two taxes. Select `More lines`, select the lines and `Save and next`. Pennywise saves the split at once and shows it, with `Change the split` and `Undo`.

The split follows the budget: each line gets a share by its amount per year on the date of the payment, to the cent. When these amounts are all zero, the parts are equal.

A payment from before the start of a line uses the first amount of that line. So a line that you add later gets its share of older payments. A payment from after the stop of a line that you chose uses its last amount. This applies only to the split: the budget of a past date stays the same, and a payment that is placed already keeps its parts.

You can change the parts. They must add up to the latest payment, or Pennywise refuses them and shows the difference. Then:

- if you did not change the parts, each other payment of the question follows the budget on its own date;
- if you changed them, the other payments of the question get the same proportion.

## What is in a bill

One payment can hold more than one thing, for example an insurance package. Select `There is more in this bill` at a question or on the page of a payment, or `What is in this bill` at a rule. The page starts with the lines that you chose before. Give each part its amount in this bill, add a part, or take one out. A press on a line under `Add a part` adds it. Without script, `Calculate` updates the sum.

`Use this for every bill from <date>` keeps the parts with the company and divides each next bill. The date is that of the first bill with this amount. The tick is on when you paid the company twice or more. Without the tick the parts count only for this payment.

When a part differs from its budget line, `Change the budget from <date>` gives the line the new amount from that date.

When a later bill has another amount, Pennywise keeps the difference as unknown and asks one question on `To do`: which part it is. Your answer divides all bills from that date. With `It is a new part` you add it on the page of the bill. When there is no budget line for it yet, add the line in the budget first. The page has a link to the budget.

## Rules

Select `Always do this from now on` to make a rule from your answer. The sentence below the box says what the rule will do. The rule also places other open questions that it matches.

A rule looks at the other account, the creditor ID and the mandate of the payment, as far as it has them. Without those, it looks for the name of the other party, or else the description, without numbers of four digits or more. A rule always looks at the direction, so a rule for money that you pay does not place money that you receive. When a payment has nothing to make a rule from, there is no box.

For each payment, Pennywise follows this order:

1. A payment to or from another own account is a transfer.
2. Else the matching rule with the most conditions places it.
3. When two such rules say different things, it is a question.
4. When no rule matches, it is a question.

A rule that you make from a question does not look at the amount. It applies to all amounts of that party, also to those of another question with other amounts. A later rule with the same conditions replaces it. For a rule of a shop this is different, see [The same shop](#the-same-shop).

A rule that puts a payment on more than one line always divides it by the budgeted amounts. Changed parts apply only to the answer that you give now.

A rule stops placing payments that are dated on or after the stop of one of its lines. Such a payment is a question. Answer it with `Always do this from now on`: a rule with the same conditions replaces the old one.

### See and remove rules

`Rules for payments` (`/transacties/regels`) shows each rule in words and the number of payments that it placed. Select that number to see the payments. A rule for a creditor ID without a mandate covers all direct debits of that company, and says so. Rules for different mandates that read the same get a number, such as `(1 of 2 that read the same)`.

You cannot change a rule. To change it, remove it, or make a new one with the same conditions. When you remove a rule that placed payments, you choose:

- `Remove, back to the questions`: its payments are not placed any more. Payments that somebody placed by hand do not change;
- `Remove, leave them`: its payments stay where they are.

When another rule also matches payments that went back to the questions, that rule places them at the next import.

## Find and correct payments

`Transactions` (`/transacties`) shows the payments in one line each, the newest first, under a heading for each month with what went out and what came in. These totals leave out moves between own accounts, except on `Own accounts` and on the list of one account. Select a payment, or press Enter, to open it: what the bank says, who or which rule placed it, the parts of a split, and `Change the budget line`, `Split` and `Give it a name`. The search field finds a name, an amount such as `58,40` or `58`, a budget line, the description, the other account, the reference, the mandate or the creditor ID. The chips show `All`, `To do`, the joint budget, each person, `Own accounts` or `Not in the budget`. `More filters` holds one budget line and the dates: open `Budget line` and press a line; a line with parts counts all parts, also the parts that stopped. A stopped line or part says when it stopped. A filtered list also shows the total of all payments that match. With a filter on a budget line or a person, only the part of a split payment that matches counts. A page has 100 payments; `Show earlier` goes back in time. The page of a budget line shows its 20 newest payments in the same way, with a link to all of them.

### Money that comes back on a cost

Somebody else can pay a part of a bill, for example an employer. Put that money on the line of the cost. In the question about it (`Which cost does this pay back?`), a cost line with a fitting name is under `Fits best`, with `pays a part of this cost`.

With a filter on that line, and on the page of the line, Pennywise then shows `Paid`, `Came back` and `Own costs` (paid minus came back), and the budget of the same period. When nothing came back, it shows only `Paid`. The period is that of `From` and `Up to and including`. Without them, it starts in the month of the first payment and ends with this month. With a filter on a search, a rule or an account, there is no budget.

A repayment is never the last payment of a bill, so it does not change what must stay in the savings account for bills. A reserve fills up again with money that comes back. A `Refund` line has only its total.

Each placed payment says who or what placed it: a person, a rule, or `Recognised as an own account`.

To correct one, open it, select `Change the budget line` and press the new line, or give another answer and select `Save`. Only this payment moves. The message has `Undo`, which puts the payment back and takes the new rule away. When the rule that placed the payment before is removed in the meantime, `Undo` changes nothing and the page says so. There is no `Undo` for a payment that belonged together with another one. With `Always do this from now on`, the new rule replaces a rule with the same conditions, and places open payments. Other payments that are already placed stay where they are. When the rule that placed the payment before still exists and says something else, the page tells you, with a link to it.
