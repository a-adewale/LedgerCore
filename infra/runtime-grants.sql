-- Run as the migration owner after migrations. Create ledger_runtime before applying.
GRANT USAGE ON SCHEMA public TO ledger_runtime;
GRANT SELECT ON "Accounts", "Members", "Payments", "Journals", "AuditEvents", "Notices", "Reconciliations"
    TO ledger_runtime;
GRANT INSERT ON "Accounts", "Members", "Payments", "Journals", "AuditEvents", "Notices", "Reconciliations"
    TO ledger_runtime;
GRANT UPDATE ("Name", "Role", "Active") ON "Members" TO ledger_runtime;
GRANT UPDATE ("State", "PostedAt", "ReviewerId", "ApproverId") ON "Payments" TO ledger_runtime;
GRANT SELECT, INSERT ON "PaystackFundings" TO ledger_runtime;
GRANT UPDATE ("CheckoutUrl", "PaymentId") ON "PaystackFundings" TO ledger_runtime;
GRANT USAGE ON SEQUENCE "AuditEvents_Id_seq", "Notices_Id_seq" TO ledger_runtime;
