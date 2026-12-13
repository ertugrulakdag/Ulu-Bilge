-- OAuth kurulumunu yeniden çalıştırmak mevcut istemci ve yönlendirme kayıtlarını korur.
CREATE TABLE IF NOT EXISTS public.oauthclients (
    clientid varchar(128) COLLATE "C" PRIMARY KEY,
    displayname varchar(128) NOT NULL,
    isactive boolean NOT NULL DEFAULT true,
    createdatutc timestamp(3) with time zone NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS public.oauthclientredirecturis (
    clientid varchar(128) COLLATE "C" NOT NULL REFERENCES public.oauthclients (clientid),
    redirecturi varchar(2048) COLLATE "C" NOT NULL,
    redirecturihash bytea NOT NULL CHECK (octet_length(redirecturihash) = 32),
    PRIMARY KEY (clientid, redirecturihash)
);

-- convert_to STABLE olduğundan generated column içinde kullanılamaz.
-- Trigger, URI'nin tam UTF-8 baytlarını yerleşik SHA-256 ile özetler; pgcrypto gerektirmez.
CREATE OR REPLACE FUNCTION public.set_oauth_redirect_uri_hash()
RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    NEW.redirecturihash := pg_catalog.sha256(pg_catalog.convert_to(NEW.redirecturi, 'UTF8'));
    RETURN NEW;
END;
$$;

CREATE OR REPLACE TRIGGER tr_oauthclientredirecturis_hash
BEFORE INSERT OR UPDATE ON public.oauthclientredirecturis
FOR EACH ROW EXECUTE FUNCTION public.set_oauth_redirect_uri_hash();
