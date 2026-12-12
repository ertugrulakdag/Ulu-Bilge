ALTER TABLE public.usertokens
    ADD COLUMN IF NOT EXISTS securitystamp uuid,
    ADD COLUMN IF NOT EXISTS oauthclientid varchar(128),
    ADD COLUMN IF NOT EXISTS oauthresource varchar(2048),
    ADD COLUMN IF NOT EXISTS oauthscope varchar(256);
