# What is in the pot

The joint account pays all bills. The money for bills that do not come every month waits in a savings account, and goes back to the joint account when such a bill comes. The start page shows that savings account. To see it, choose the account on the page `Own accounts` and make a budget.

The balance is counted from a balance that you type once at the account. See [accounts.md](accounts.md). The page says from which typed balance it is counted. Without a typed balance, the page shows what must stay in the account and a button to type it.

## The four parts

The four parts add up to the balance. They include only the lines of the joint budget.

While [extra](budget.md#use-the-extra) of a joint line waits for its transfer, the page also shows `To move to` with the account. The amount is not in `No purpose yet`.

| Part | What it holds |
|---|---|
| For bills that are coming | Each bill that does not come every month: what must be there now, the full amount and the month. The five largest bills are open. On a narrow screen, such as a phone, the month is on a second line, below the name |
| Reserved for emergencies | Each reserve with its amount. A reserve is `full`, or it shows its target. After use, it shows the date and the payment |
| Buffer | The amount that [always stays](#what-always-stays) on the account for bills |
| No purpose yet | The rest: the balance minus the three parts above. When the balance is too small, the line shows how much is short |

Select the name of a bill or a reserve to see its payments. `Coming up` shows the next three bills that are not late.

## Bills that are coming

For a bill that does not come every month, Pennywise calculates:

    amount × months started since the last payment ÷ months between payments, at most the amount

- A month that has started counts as a whole month. On the day of the payment, the result is 0. When [your month starts on another day than 1](budget.md#the-month-of-the-household), the months are the times your month started since the payment.
- The last payment is the latest money that went out on this budget line.
- You can [type the month](budget.md#the-month-of-a-bill) in the budget. A typed month goes before the month of the last payment. Pennywise then counts from one period before the first day of that month.
- With a typed month, the last payment pays the month of the bill that is nearest to it. The bill is late when the next month has passed without a payment.
- When no payment and no month is known, the bill counts in full.
- When the next date is past and there is no new payment, the bill is late and counts in full.
- The amount is the one of the next payment date.
- A bill in a rhythm of weeks counts with one full amount, or with each payment that is still due this month when that is more.

## What always stays

On the page `Own accounts`, open the account where the money for bills waits and type the amount at `Always stays here`. This is the buffer. It is € 250 when you never typed it.

## Reserves

A reserve is money for something that may not happen.

- It gets 1/12 of its yearly amount on the day each [month of the household](budget.md#the-month-of-the-household) starts, until it holds the yearly amount. Then it is `full`.
- A payment on its line takes money out of it. Then it fills up again. When the payment is more than the reserve held, the page shows the difference.
- Money that comes back on its line goes into it again, at most up to the yearly amount.
- A higher yearly amount makes it fill up to the new amount. A lower one moves the rest to `No purpose yet`.

In the budget, select the line of the reserve and type what is already set aside at `Set aside now`. The reserve then counts from that day. If nobody typed it, Pennywise counts the reserve as full before its first payment. It is full with the yearly amount that counted when the budget started, or on the start date of a line that you added later. A higher amount after that builds up like any other.

### A full reserve pauses

A full reserve gets nothing, so it leaves the monthly deposit. After you use it, it comes back in the deposit until it is full again. The new deposit counts from the day the next month starts, and the start page says when it changes and why. See [Deposit](budget.md#deposit).

## Example

This picture shows made-up data on 31 December 2026.

<img src="../site/assets/pot.png" alt="The start page of Pennywise on a phone: a balance of € 4.000, bills of € 1.415, reserves of € 955, a buffer of € 250 and € 1.380 with no purpose yet" width="390">

| Bill | Amount | Known | Months started | Must be there |
|---|---|---|---|---|
| Municipal taxes | € 780 each year | paid on 25 February 2026 | 11 of 12 | 780 × 11 ÷ 12 = € 715 |
| Car insurance | € 600 each year | paid on 15 March 2026 | 10 of 12 | 600 × 10 ÷ 12 = € 500 |
| Contents insurance | € 240 each year | comes in June, no payment | 7 of 12 | 240 × 7 ÷ 12 = € 140 |
| Water | € 90 each 3 months | paid on 20 November 2026 | 2 of 3 | 90 × 2 ÷ 3 = € 60 |

The bills are € 1.415 together.

`Home repairs` is a reserve of € 600 each year. It was full until a payment of € 250 on 10 October, which left € 350. It got € 50 on 1 November and on 1 December, so it holds € 450. `Health insurance excess` (€ 385) and `Pest control` (€ 120) are full. The reserves are € 955 together.

The buffer is € 250. No purpose yet is 4.000 − 1.415 − 955 − 250 = € 1.380.

## The next 12 months

When there is a balance, the page looks 12 months ahead, from this month. It shows the month with the least money, and the bills of that month. When the balance does not hold what must stay, it warns instead, with the month that misses the most and the amount that is missing. The warning also names each bill without a known month.

- **In** is what the monthly deposit holds for bills that do not come every month, and for reserves. The deposit of this month counts as already in the balance.
- **Out** is each of those bills in its month. A late bill is in this month. For a bill in a rhythm of weeks, this month has each payment that is still due, and the later months have an equal share.
- A reserve is never spent in the forecast. It gets money until it is full.
- A bill without a known month is not paid in the forecast. Its full amount must stay all year.
- Lines that come every month, savings and refunds are not in the forecast.

Open `Each month` to see the 12 months.

In the example, the lowest balance is € 3.175 in March, after the car insurance. From January to March, € 215 comes in each month: € 165 for the bills and € 50 for `Home repairs`. Then that reserve is full, and € 165 comes in.

## Check this

A number can be wrong when Pennywise does not know enough. The part `Check this` then says why:

- nothing newer than 14 days is imported or typed;
- the statement of this account does not cover the whole period since the typed balance, so interest and other payments can be missing;
- payments are still to do;
- a bill is late;
- no payment and no month is known for a bill;
- nobody typed what is set aside for a reserve.

A doubt does not change a number.
