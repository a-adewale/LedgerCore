DO $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM "Payments" p LEFT JOIN "Journals" j ON j."PaymentId" = p."Id"
        WHERE (p."State" = 'Posted') IS DISTINCT FROM (j."PaymentId" IS NOT NULL)
            OR (p."State" = 'Posted') IS DISTINCT FROM (p."PostedAt" IS NOT NULL)
            OR j."Amount" <> p."Amount" OR j."DebitAccountId" <> p."FromId" OR j."CreditAccountId" <> p."ToId"
    ) THEN
        RAISE EXCEPTION 'Posted payment does not match its journal';
    END IF;

    IF EXISTS (
        SELECT 1 FROM "Accounts" a
        LEFT JOIN (
            SELECT account_id, SUM(delta) AS balance FROM (
                SELECT "DebitAccountId" AS account_id, -"Amount" AS delta FROM "Journals"
                UNION ALL
                SELECT "CreditAccountId", "Amount" FROM "Journals"
            ) entries GROUP BY account_id
        ) j ON j.account_id = a."Id"
        WHERE a."Balance" <> COALESCE(j.balance, 0) OR (a."OwnerId" IS NOT NULL AND a."Balance" < 0)
    ) THEN
        RAISE EXCEPTION 'Account balance differs from the journal or is overdrawn';
    END IF;

    IF (SELECT COALESCE(SUM("Balance"), 0) FROM "Accounts") <> 0 THEN
        RAISE EXCEPTION 'Ledger does not sum to zero';
    END IF;

    BEGIN
        UPDATE "Journals" SET "Amount" = "Amount"
        WHERE "PaymentId" = (SELECT "PaymentId" FROM "Journals" LIMIT 1);
        RAISE EXCEPTION 'Journal accepted an update';
    EXCEPTION WHEN check_violation THEN
        NULL;
    END;

    BEGIN
        DELETE FROM "AuditEvents" WHERE "Id" = (SELECT MIN("Id") FROM "AuditEvents");
        RAISE EXCEPTION 'Audit trail accepted a delete';
    EXCEPTION WHEN check_violation THEN
        NULL;
    END;
END $$;
