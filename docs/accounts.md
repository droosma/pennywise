# Balances of the accounts

The page `Accounts` in the menu lists each own account with the balance on 1 January, the balance now and the difference. The last row adds up the accounts that have a balance. An account without a balance shows `Type a balance` and is not in the sum. When there is more than one year, you can choose the year.

## Type a balance

Select `Type balances`. The page has one date, today to start with, and a field for each account. An empty field is left out. Beside each field stands what Pennywise counts for the date. To see the count for another date, select `Count for this date`. `Save` keeps all balances at once, and `Undo` takes them away again.

## How Pennywise counts

A balance counts as the balance at the end of that day. Pennywise adds the payments after it, or takes away the payments before it.

- With a statement of the account, these are its own payments.
- Without one, these are the transfers that the other statements show. Interest and other payments are not in it, and the page says so.
- Where the statement does not cover the period, or has a gap, Pennywise uses the transfers in the other statements there, and names the gap.
- Of two balances of one date, the one that you typed last counts.

An open row says from which typed balance the newest amount is counted, and from which the 1 January amount is counted. When that is a balance of an earlier year, the statement must also cover the time since then, or the row names what is missing. Pennywise keeps the first and last date of each imported file for this. A time without payments inside one file is not a gap.

## A second balance

A second balance is a check. When it differs from the count, the row says how much has no payment. Pennywise counts on from the typed balance and changes nothing to make it fit.

Open a row to see each typed balance with who typed it. Select `Remove` to remove a wrong one. `Undo` puts it back.
