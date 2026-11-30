-- identity/0004: step three of the secret store unification (docs/design/14 "One secret store", DECISIONS-LOG round 44, PROPOSED).
--
-- credential keeps its place as the Passport registry (PostgresCredentialDirectory, credential_lease) but stops holding secret bytes.
-- soul_dek goes away: its only live rows were the access-token signing key and the install DEK that sealed GitHub App keys, and both
-- now live in the secret store (identity/0002 and 0003, copy step). The drop is irreversible, so it refuses to run while any live
-- row has not been copied and read back.
--
-- Refusal means: start the previous release once so its copy step runs (it sets copied_at), then start this one.

DO $$
DECLARE
    uncopied_credentials integer;
    unknown_credentials  integer;
    uncopied_keys        integer;
    browser_profiles     integer;
BEGIN
    -- GitHub App keys: active app_key rows that were never copied.
    SELECT count(*) INTO uncopied_credentials
      FROM credential
     WHERE service = 'github_app' AND kind = 'app_key' AND soul_id IS NULL AND status = 'active' AND copied_at IS NULL;
    IF uncopied_credentials > 0 THEN
        RAISE EXCEPTION 'identity/0004 refused: % active GitHub App key row(s) in credential have no copied_at. Run the previous release once so the copy runs, then retry.', uncopied_credentials
            USING ERRCODE = 'check_violation';
    END IF;

    -- Any other active row holds ciphertext that nothing else would carry across; dropping the column would destroy it.
    SELECT count(*) INTO unknown_credentials
      FROM credential
     WHERE status = 'active' AND NOT (service = 'github_app' AND kind = 'app_key' AND soul_id IS NULL);
    IF unknown_credentials > 0 THEN
        RAISE EXCEPTION 'identity/0004 refused: % active credential row(s) are not GitHub App keys and have no copy in the secret store.', unknown_credentials
            USING ERRCODE = 'check_violation';
    END IF;

    -- Signing key DEKs. The install scope is the App key DEK: it is covered by the credential rows above, which it sealed.
    SELECT count(*) INTO uncopied_keys
      FROM soul_dek
     WHERE retired_at IS NULL AND copied_at IS NULL AND scope <> 'install';
    IF uncopied_keys > 0 THEN
        RAISE EXCEPTION 'identity/0004 refused: % live soul_dek row(s) have no copied_at. Run the previous release once so the copy runs, then retry.', uncopied_keys
            USING ERRCODE = 'check_violation';
    END IF;

    -- browser_profile has no writer; refuse if that ever stopped being true, rather than drop data.
    SELECT count(*) INTO browser_profiles FROM browser_profile;
    IF browser_profiles > 0 THEN
        RAISE EXCEPTION 'identity/0004 refused: browser_profile holds % row(s) sealed under soul_dek and has no secret store copy.', browser_profiles
            USING ERRCODE = 'check_violation';
    END IF;
END
$$;

ALTER TABLE credential
    DROP COLUMN ciphertext,
    DROP COLUMN nonce,
    DROP COLUMN dek_id,
    DROP COLUMN copied_at;

ALTER TABLE browser_profile
    DROP COLUMN dek_id;

DROP TABLE soul_dek;
