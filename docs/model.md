# Local model

Pennywise can ask a model that you run in your own house where open payments belong. The model only proposes. You decide. Without a model, everything else works as before.

Read [What the model gets](#what-the-model-gets) before you connect one. [Import and rules](import.md#after-an-import) shows where the proposals come in the work after an import.

## Connect a model

You need a server with an OpenAI-compatible chat completions interface that accepts a JSON schema for the answer (`response_format` of the type `json_schema`). Pennywise does not install or start a model.

Set these environment variables before you start Pennywise, in the same way as the other [settings](../README.md#settings). Start Pennywise again after a change.

| Environment variable | What it does |
|---|---|
| `Model__Url` | The base address of the server, with `http` or `https`. Pennywise adds `/chat/completions`. Without it, there is no model |
| `Model__Name` | The name of the model at that server. You need it when `Model__Url` is set |
| `Model__Key` | The key of the server, if it asks for one. Never put it in a file in this repository |
| `Model__Think` | `true` or `false`. `false` lets the model answer without thinking first. Without it, `true` |
| `Model__Limit` | From which chance, 0 to 100, a proposal is in the list to answer with yes or no. Without it, `80` |

When a setting is wrong or the address is on the internet, Pennywise starts without a model and writes an error to its log: `Pennywise works without a model`.

### A server on the same machine

Use the address of the machine itself, for example:

```bash
export Model__Url=http://127.0.0.1:8080/v1
export Model__Name=my-model
```

Use the port of your server, and the name that your server gives the model. What the model gets stays on this machine, if the server itself sends nothing on.

### A server elsewhere at home

The model can run on another machine, for example a laptop with a faster processor. Set that server to listen on its network address, not only on `127.0.0.1`, and let its firewall accept the machine with Pennywise. Then use its private address:

```bash
export Model__Url=http://192.168.1.20:8080/v1
export Model__Name=my-model
```

With `http`, the payments go over your network without encryption. With `https`, the machine with Pennywise must trust the certificate of the server.

The other machine can be off. Pennywise then works as usual and tries again later.

### Private addresses only

Pennywise connects only to these addresses: `127.0.0.0/8`, `::1`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `100.64.0.0/10` (Tailscale), `fc00::/7` and `fe80::/10`. A name is allowed when all its addresses are in these ranges. Pennywise checks each new connection, so a name that later points to the internet is refused too. It uses no proxy, follows no redirect and downloads no certificates.

## What the model gets

For each group of open payments that look alike, Pennywise sends:

- the name of the other party, or the [name you gave it](import.md#a-name-of-your-own);
- the direction (money in or out), and how the latest payment was paid;
- the number of payments;
- at most 24 amounts, the months, and at most 5 different descriptions;
- the budget lines that have an amount today, also the personal ones: their number in Pennywise, kind, group, name, part, amount and how often it comes;
- at most ten groups that somebody placed before, each with the same data, where it belongs, and whether it has the same creditor as the group that is asked about. Money that comes in from a person of the household is not one of them.

Pennywise sends no account numbers. It does not send the account number, the creditor ID, the mandate or the reference of a payment. It cannot know all that the bank or you wrote in a text, so before it sends a name or description it replaces what looks like an account number, and each number of four digits or more, with `#`. Years and dates stay. A text is at most 300 characters.

Pennywise does not send:

- money that comes in from a person of the household. It is asked as the [monthly deposit](import.md#deposits) of that person or as money that is paid back;
- payments of a group in `What belongs together` that is not answered. After `No` on the group they are ordinary questions, and the model can be asked.

A stored proposal for such a payment is not shown.

Names of people and companies stay, in the payments and in the budget lines.

The server sees all of this. Its logs and its storage are under the control of the person who runs it.

## Proposals

Pennywise asks the model about the groups of the questions page in the background: at the start, after an import, after a change of the budget, after `No` on a group in `What belongs together` and after `Undo` of such a group. It asks about four groups at the same time, and keeps the answers as proposals. A proposal places nothing until somebody says `Yes` to it. Pennywise asks for the reason in English, the language of the screens. A proposal that was made for another language is not shown, and Pennywise asks again.

A group that is in this list is not asked in `One at a time` too. In `To do` its row shows the proposal. The page `Proposals from your own model` (`/transacties/voorstellen`) lists each group with a proposal of `Model__Limit` or more. Nothing is chosen beforehand, and each answer is saved at once. `Yes` places the payments of that group as your answer and makes its rule. A group with one payment outside the budget makes no rule. `No` keeps the group as a question, and the proposal is not in the list again. `Something else` opens the question of the group and comes back to the list. `Undo` takes an answer back while the page is open. A bill that you divide after `Something else` shows as saved in the list and has no `Undo` there. When a proposal changed after you opened the page, nothing is saved for it.

The questions page fills in a proposal below `Model__Limit` and shows which model thinks so. Nothing is saved until you save the answer. After an import, the page shows the number of own accounts to confirm, of proposals and of other questions. These pages also say when the model is busy (`Model: busy`) or cannot be reached (`Model: not reachable`).

- When the model is away, Pennywise tries again after 1 minute, then after 5 minutes and then every 15 minutes. A server that does not answer in time, or says that it is busy, is away. The time limit is 300 seconds with thinking and 120 seconds without.
- When an answer cannot be used, Pennywise asks once more and then keeps `unknown`. A wrong key or a wrong address on the server has this result too. After you correct it, give `Model__Name` another value, or add or stop a budget line, to ask again.
- A group is asked once for each model and budget. When a budget line is added or stopped, Pennywise asks again for the `unknown` answers and the proposals below `Model__Limit`. Another `Model__Name` asks again for all open groups.
- An answer on the questions page wins over an answer of the model that comes later.

[The privacy statement](../site/privacystatement.html) says what Pennywise keeps of a proposal.

## Measure a model

`samples/groups.json` holds made-up budget lines, earlier answers and groups of payments with the right answer. To ask your model about each group, set `Model__Url` and `Model__Name` and run this command from the root of the repository:

```bash
dotnet run --project tools/Pennywise.Measure
```

It needs no running Pennywise, and it opens no data folder. `Model__Key` and `Model__Think` work as above. It does not use `Model__Limit`.

It prints a line for each group: right or wrong, with the proposed lines and the chance, or why the answer cannot be used. At the end it prints the number of groups and of unusable answers, and the number of right and wrong proposals at a chance of 90, 80 and 60. An answer of `unknown` is not a proposal. When the model is away, the command stops with `Stopped:` and the reason.

Use these numbers to choose `Model__Limit` and `Model__Think`. A higher limit gives fewer proposals to approve. These are made-up payments, so your own payments can give other results. To measure with another file of the same form, give its path after `--`. Do not put real payments in a file in this repository.
