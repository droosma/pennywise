# Sign-in

Only Microsoft accounts on a list get into Pennywise. Microsoft learns that you sign in, and nothing else.

## Register the app at Microsoft

You do this one time, in the [Microsoft Entra admin center](https://entra.microsoft.com). Microsoft can change the names on these screens.

1. Go to **Entra ID** > **App registrations** and select **New registration**.
2. Give the app a name, for example `Pennywise`.
3. At **Supported account types**, select **Any Entra ID Tenant + Personal Microsoft accounts**. Then select **Register**.
4. On the **Overview** page, copy the **Application (client) ID**.
5. Under **Manage**, select **Authentication**. Select **Add Redirect URI**, then **Web**. Enter `http://localhost:5090/signin-oidc` and select **Configure**.
6. Select **Certificates & secrets** > **Client secrets** > **New client secret**. Select an expiry time and select **Add**.
7. Copy the **Value** of the secret, not the **Secret ID**. Microsoft shows the value only one time.

When the secret expires, make a new one and start Pennywise with it.

## Start with the app registration

Set the client ID and the secret as environment variables. Never put the secret in a file in this repository.

```bash
export Auth__Microsoft__ClientId='<application (client) ID>'
export Auth__Microsoft__ClientSecret='<secret value>'
dotnet run -c Release --no-launch-profile --project src/Pennywise.Host -- --urls http://localhost:5090
```

Pennywise needs both variables at each start. Without them, the sign-in page says `Signing in with Microsoft is not set up`.

## Add a user

Do this for the first user, when the list is empty.

1. Open <http://localhost:5090>. Use this address, because it must agree with the redirect URI.
2. Select `Sign in with Microsoft` and sign in.
3. The page `No access` shows the id of your account, `aad:<tenant id>:<object id>`. Copy it.
4. Stop Pennywise.
5. Set the id and start Pennywise again:

   ```bash
   export Auth__AllowedUsers__0='aad:<tenant id>:<object id>'
   dotnet run -c Release --no-launch-profile --project src/Pennywise.Host -- --urls http://localhost:5090
   ```

6. Open <http://localhost:5090> again. You see the page `Overview`.

To add more than one account at this time, also set `Auth__AllowedUsers__1`, and so on. For one account, `Auth__AllowedUsers` works too. Pennywise does not start when a value does not have the form `aad:<tenant id>:<object id>`.

The setting only fills an empty list. After that, the list is the table `app_user` in the database, and a change of the setting adds and removes nothing. The log shows a warning when the setting has an account that is not on the list. Change the list on the page `Access`: select your name at the top.

When an account that is not on the list signs in, the log shows a warning with its id, one time for each sign-in.

## Let somebody else in

1. The other person signs in. The page `No access` appears.
2. Select your name at the top. On the page `Access` (`/instellingen/toegang`), select `Add` next to their name and confirm.
3. The other person loads a page again and is in.

Pennywise keeps the list of waiting accounts only in memory, at most the last 20. After a restart, the person signs out and in again to be on it. On the same page you can decline a waiting account, or remove an account from the list and confirm. You cannot remove your own account.

## Sign out

Select `Sign out` at the top of a page. Pennywise ends this sign-in, so that an old copy of its cookie does not work any more. Other devices stay signed in. Your Microsoft account itself stays signed in in the browser.

A sign-in from before this version has no number that Pennywise can end. Such a cookie does not work any more: sign in again one time.

## Say who you are

A budget line, an income and an account belong to `Gezamenlijk` or to a person, such as `Sam`. The persons are the names in the budget, so the second partner has a budget and accounts before the first sign-in.

Each account that signs in can be one person, and each person can have one account. When your account has no person yet, the page `Overzicht` asks `Who are you?`. On the page `Toegang` you can choose or change `This is` for each user. To rename a person is not possible.

A new choice does not move accounts. The accounts that got a person at the first choice stay with that person.

When the budget has no person, an account can only be `Gezamenlijk`. Add a budget line or an income for the person first.

An account from before this choice has the sign-in name of its owner. When that user chooses a person, the account gets that person.

## Sign-in without Microsoft, for development

A Debug build in the Development environment has a fake account. `dotnet run` gives both. Use a data folder for development only. Without `Data__Folder`, each start gets a new temporary folder, which is removed when the app stops. To keep the data between starts, choose a folder of its own. Pennywise does not start in Development on your [real data](../README.md#development-and-your-data). A folder that an earlier version made is refused too: choose a new one.

```bash
export Data__Folder="$HOME/pennywise-dev"
export Auth__FakeLogin__Enabled=true
export Auth__AllowedUsers__0='aad:00000000-0000-0000-0000-000000000000:00000000-0000-0000-0000-000000000001'
dotnet run --project src/Pennywise.Host
```

Open <http://localhost:5090> and select `Fake sign-in (development only)`.

Pennywise does not start with `Auth__FakeLogin__Enabled=true` in other builds or environments.
