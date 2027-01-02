# Balances of the accounts

The page `Accounts` in the menu lists each own account with the balance on 1 January, the balance now and the difference. An account without a balance shows `Type a balance` and is not in the sum. When there is more than one year, you can choose the year.

## Expected transfers

After you move [extra of a budget line](budget.md#use-the-extra) to an account, the page `Accounts` shows that the transfer is expected. Pennywise recognises it in a bank file when it is between the same accounts, has the same amount and is at most 14 days later. It is then no question. After 14 days the page asks whether it is still coming: `Yes, still coming` waits 14 days more, `It is made` is for a transfer that no bank file shows, and `No, undo` puts the money back on the lines.

## Which accounts are in the year

An account has a year only when its payments are known from 1 January until the date of its newest balance. This is so in one of these cases:

- The statement of the account covers that time. A gap of at most 7 days at the start or the end does not count.
- You typed a balance at most 7 days before 31 December, or on 1 January, and a later balance. For a year that is over, the later balance must be at most 7 days before 31 December, or on 1 January after it.

When you typed more than one balance near a turn of the year, Pennywise uses the one of 31 December. Without it, Pennywise uses the one of 1 January, and then the newest earlier one.

The large number and the row `Together` add up only these accounts. Each other account shows only the balance now, with `payments not known` and, for an account that can be imported, `Import`. The row `Not in the year` adds up these balances.

The row of an account says when a part of its amount comes from transfers only, for example `payments from 1 March`, `statement until 27 November`, `transfers only since 1 July` or `1 January: transfers only since 24 December 2025`.

## Type a balance

Select `Type balances`. The page has one date, today to start with, and a field for each account. An empty field is left out. Beside each field stands what Pennywise counts for the date. To see the count for another date, select `Count for this date`. `Save` keeps all balances at once, and `Undo` takes them away again.

## How Pennywise counts

A balance counts as the balance at the end of that day. Pennywise adds the payments after it, or takes away the payments before it.

- With a statement of the account, these are its own payments.
- Without one, these are the transfers that the other statements show. Interest and other payments are not in it, and the page says so.
- Where the statement does not cover the period, or has a gap, Pennywise uses the transfers in the other statements there, and names the gap.
- Of two balances of one date, the one that was saved last counts.
- An import of an ING file adds the balance of its newest day by itself, shown as `from the statement`. A later file with the column `Resulting balance` that holds more payments of such a day saves the new balance of that day. It counts like a typed balance, and you can remove it. See [import.md](import.md#get-the-file-at-ing).

An open row says from which typed balance the newest amount is counted, and from which the 1 January amount is counted. When that is a balance of an earlier year, the statement must also cover the time since then, or the row names what is missing. When the statement covers 1 January until a later balance, Pennywise counts from that later balance. Pennywise keeps the first and last date of each imported file for this. A time without payments inside one file is not a gap.

## A second balance

A second balance is a check. When it differs from the count, the row says how much has no payment. Pennywise counts on from the typed balance and changes nothing to make it fit.

Open a row to see each typed balance with who typed it. Select `Remove` to remove a wrong one. `Undo` puts it back.
