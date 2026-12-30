# Import and rules

This page is about the Knab file, what happens to each payment in it, rules, splits and corrections. The pages to import a file and for your own accounts are in Dutch, so this page gives the Dutch words for those.

You find these pages through the menu items `Transactions` (`/transacties`) and `Questions` (`/transacties/vragen`). The number after `Questions` is the number of open questions.

## Get the file at Knab

Pennywise reads the CSV export of a Knab payment account. It does not connect to Knab. You download the file and give it to Pennywise.

In Mijn Knab, open the payment account and the tab `Zoeken en downloaden`. Select the period, select `Zoeken`, and then download the selection as CSV. These names come from public guides and Knab can change them.

One export of Knab holds at most 2,000 payments. When a file has 2,000 rows or more, Pennywise imports it and warns that payments can be missing (`Misschien ontbreken er betalingen`). Then also download a shorter period and import that file.

## Import a file

Select `Import a file` on the page `Transactions` (`/transacties/inlezen`), select the file and select `Inlezen`. The file is at most 10 MB. Pennywise stores the payments and the name of the file, not the file itself. [`samples/knab.csv`](../samples/knab.csv) is a made-up example.

Pennywise stores all of a file or nothing. It stores nothing when:

- a column of the Knab export is missing;
- a row cannot be read, for example because of a wrong date or amount, or a currency other than EUR. The page names each such row;
- the file has no payments.

### A new account

When the file is of an account that Pennywise does not know, it stores nothing yet and asks for a name (`Naam`), a kind (`Soort`) and whose it is (`Van wie`). Fill these in and select the same file again.

| Kind | Meaning |
|---|---|
| `Gezamenlijke rekening` | Joint account |
| `Lastenrekening` | Bills account |
| `Spaarrekening` | Savings account |
| `Persoonlijke rekening` | Personal account |

## Own accounts

A payment to or from one of your own accounts is a transfer. It does not count as spending, and you do not need a rule for it.

Add your other accounts on `Own accounts` (`/transacties/rekeningen`), also each savings account, with the short number that Knab uses for it. When you add an account, Pennywise places the open payments again. Payments that are already placed stay where they are. You cannot change or remove an account.

### Confirm the accounts that Pennywise finds

After an import, Pennywise can see that an account looks like your own, for example a savings account with a short number. The import result and the page `Questions` then link to `Own accounts` (`/transacties/eigen-rekeningen`). Check the name, the kind and the owner of each account, untick what is not yours, and select `Save`. Payments to and from the ticked accounts that are not placed yet become transfers. Pennywise does not offer an unticked account again.

A question about one account also has a link to this page, with `Also an own account`.

## What happens to each row

The result of an import (`Ingelezen`) counts the rows of the file. `Nieuw`, `Al bekend` and `Fouten` add up to the rows in the file.

| Count | What it holds |
|---|---|
| `Nieuw` | The payments that Pennywise stores now. The next four counts add up to it |
| `Op posten` | New payments that a rule put on budget lines |
| `Overboekingen` | New transfers between own accounts |
| `Buiten het budget` | New payments that a rule put outside the budget, with the reason |
| `Vragen` | New payments that wait for your answer |
| `Al bekend` | Rows that are already stored. You can import a file twice, or two files that overlap |
| `Fouten` | Rows with the reference of a stored payment but another date, amount or other account. Pennywise does not store them |

When there are more than 7 days between the period of the file and the period that is already stored for the account, the page warns about the gap (`Er zit een gat tussen de bestanden`). Download that period at Knab and import it too.

Pennywise keeps each payment as it was imported. You can change where it belongs, but not the payment.

## Questions

A payment that is not a transfer and that no rule places is a question. Payments that look alike are one question: the same other account, creditor ID and mandate, and the same direction (money in or out). Without those three, the name of the other party or else the description decides. Numbers of four digits or more do not count. The question with the largest total is at the top.

Each question has three answers:

| Answer | Then |
|---|---|
| `On one or more budget lines` | Select the lines. A line that stopped on or before the date of the latest payment is not in the list |
| `Transfer to or from an own account` | Select the account |
| `Outside the budget` | Type a reason |

`Save` places all payments of the question.

### Splits

One payment can cover more than one budget line, for example one bill for two taxes. Select the lines and `Save`. Pennywise first shows the split and saves nothing yet.

The split follows the budget: each line gets a share by its amount per year on the date of the payment, to the cent. When these amounts are all zero, the parts are equal.

You can change the parts. They must add up to the latest payment, or Pennywise refuses them and shows the difference. Then:

- if you did not change the parts, each other payment of the question follows the budget on its own date;
- if you changed them, the other payments of the question get the same proportion.

## Rules

Select `Always do this from now on` to make a rule from your answer. The sentence below the box says what the rule will do. The rule also places other open questions that it matches.

A rule looks at the other account, the creditor ID and the mandate of the payment, as far as it has them. Without those, it looks for the name of the other party, or else the description, without numbers of four digits or more. A rule always looks at the direction, so a rule for money that you pay does not place money that you receive. When a payment has nothing to make a rule from, there is no box.

For each payment, Pennywise follows this order:

1. A payment to or from another own account is a transfer.
2. Else the matching rule with the most conditions places it.
3. When two such rules say different things, it is a question.
4. When no rule matches, it is a question.

A rule that puts a payment on more than one line always divides it by the budgeted amounts. Changed parts apply only to the answer that you give now.

A rule stops placing payments that are dated on or after the stop of one of its lines. Such a payment is a question. Answer it with `Always do this from now on`: a rule with the same conditions replaces the old one.

### See and remove rules

`Rules for payments` (`/transacties/regels`) shows each rule in words and the number of payments that it placed. Select that number to see the payments.

You cannot change a rule. To change it, remove it, or make a new one with the same conditions. When you remove a rule that placed payments, you choose:

- `Remove, back to the questions`: its payments are not placed any more. Payments that somebody placed by hand do not change;
- `Remove, leave them`: its payments stay where they are.

When another rule also matches payments that went back to the questions, that rule places them at the next import.

## Find and correct payments

`Transactions` (`/transacties`) shows the payments, the newest first, 50 on a page. Filter by `Budget line`, `From`, `Up to and including` and `Search` (the name, the description or the other account), and select `Show`. The total is of all payments that match, on all pages. With a filter on a budget line, only the part of a split payment on that line counts.

Each placed payment says who or what placed it: a person, a rule, or `Recognised as an own account`.

To correct one, select `Place differently`, give the new answer and select `Save`. Only this payment moves. With `Always do this from now on`, the new rule replaces a rule with the same conditions, and places open payments. Other payments that are already placed stay where they are. When the rule that placed the payment before still exists and says something else, the page tells you, with a link to it.
