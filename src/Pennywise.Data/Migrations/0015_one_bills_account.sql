UPDATE account SET kind = 'Pot'
WHERE kind = 'Bills' AND EXISTS (
    SELECT 1 FROM pot_setting JOIN account AS chosen ON chosen.id = pot_setting.bills_account_id
    WHERE chosen.kind <> 'Joint' AND chosen.id <> account.id);
