-- Run once using owner.mjs. The transaction includes the verified organization email digest.
create schema pn_owner;
revoke all on schema pn_owner from public, anon, authenticated;
create table pn_owner.pending (
  email_hash bytea primary key check (octet_length(email_hash) = 32)
);
revoke all on pn_owner.pending from public, anon, authenticated;
insert into pn_owner.pending values (decode(current_setting('pn.owner_sha256'), 'hex'));

-- Only an Auth record with a confirmed email can consume the single pending grant.
create function pn_owner.claim(account uuid) returns void
language plpgsql security definer set search_path = '' as $$
begin
  delete from pn_owner.pending p using auth.users u
    where u.id = account and u.email_confirmed_at is not null
      and u.deleted_at is null and u.is_anonymous is false
      and p.email_hash = sha256(convert_to(lower(trim(u.email)), 'UTF8'));
  if found then
    insert into public.pn_profiles(id, role) values (account, 'admin')
    on conflict(id) do update set role = 'admin';
  end if;
end $$;
revoke all on function pn_owner.claim(uuid) from public, anon, authenticated;

create function pn_owner.on_confirmation() returns trigger
language plpgsql security definer set search_path = '' as $$
begin
  perform pn_owner.claim(new.id);
  return new;
end $$;
revoke all on function pn_owner.on_confirmation() from public, anon, authenticated;
create trigger pn_owner_verified after insert or update of email, email_confirmed_at on auth.users
for each row when (new.email_confirmed_at is not null and new.email is not null)
execute function pn_owner.on_confirmation();

-- Also cover a registration completed before installation.
select pn_owner.claim(u.id) from auth.users u join pn_owner.pending p
  on p.email_hash = sha256(convert_to(lower(trim(u.email)), 'UTF8'))
  where u.email_confirmed_at is not null and u.deleted_at is null and u.is_anonymous is false;
