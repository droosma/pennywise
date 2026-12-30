# Local model

Pennywise can connect to a model that runs in your own house, on a server with an OpenAI-compatible interface. Set `Model__Url` to its base address, for example `http://127.0.0.1:8080/v1`, and set `Model__Name`. Without `Model__Url` there is no model.

## Proposals

Pennywise asks the model about each group of open payments of the questions page, in the background: after an import and at the start, four groups at the same time. It keeps the answers as proposals. A proposal places nothing until somebody approves it.

The page `Proposals from your own model` (`/transacties/voorstellen`) lists each group with a proposal of `Model__Limit` or more, with a tick. `Everything ticked is right` places the payments of the ticked groups as your answer and makes their rules. A group with one payment outside the budget makes no rule. A group without a tick stays a question and is not in the list again. When the list changed after you opened it, nothing is saved.

The questions page fills in a proposal below `Model__Limit` and shows which model thinks so. Nothing is saved until you save the answer. After an import, the page shows the number of own accounts to confirm, of proposals and of other questions. These pages also say when the model is busy or cannot be reached.

For each group the model gets the name of the other party, the direction, how each payment was paid, how many payments there are, their amounts, months and descriptions, and whether an earlier answer has the same creditor. It also gets the budget lines with their names and amounts, and up to ten groups that somebody placed before. Pennywise removes account numbers and long numbers from the texts.

- When the model is away, Pennywise tries again after 1 minute, then after 5 and then every 15 minutes.
- When an answer cannot be used, Pennywise asks once more and then keeps `unknown`. A wrong key has this result too. Give `Model__Name` another value, or add a budget line, to ask again.
- A group is asked once for each model and budget. When a budget line is added or stopped, Pennywise asks again for the proposals below `Model__Limit`, which is 80 without a setting. Another `Model__Name` asks again for all open groups.
- An answer on the questions page wins over an answer of the model that comes later.

Pennywise connects only to these addresses: `127.0.0.0/8`, `::1`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `100.64.0.0/10` (Tailscale), `fc00::/7` and `fe80::/10`. It checks each new connection, so a name that later points to the internet is refused too. It uses no proxy, follows no redirect and downloads no certificates. When a setting is wrong or the address is on the internet, Pennywise starts without a model and writes an error to its log.

## Measure a model

`samples/groups.json` holds made-up groups of payments with the right answer. To ask your model about each group, set `Model__Url` and `Model__Name` and run this command from the root of the repository:

```
dotnet run --project tools/Pennywise.Measure
```

It prints each answer, and the number of right and wrong proposals at a chance of 90, 80 and 60. `Model__Key` and `Model__Think` are optional.
