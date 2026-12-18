ALTER TABLE Sales
    ADD COLUMN ClientRequestId TEXT;

ALTER TABLE Sales
    ADD COLUMN RequestFingerprint TEXT;

CREATE UNIQUE INDEX UX_Sales_ClientRequestId
    ON Sales(ClientRequestId)
    WHERE ClientRequestId IS NOT NULL;
