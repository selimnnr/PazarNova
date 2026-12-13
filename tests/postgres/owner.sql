-- Local fixture only, never run against Supabase.
begin;
alter table auth.users add column email text, add column email_confirmed_at timestamptz,
  add column deleted_at timestamptz, add column is_anonymous boolean not null default false;
select set_config('pn.owner_sha256',encode(sha256(convert_to('owner@example.test','UTF8')),'hex'),true);
\ir ../../supabase/002_owner.sql

insert into auth.users(id,email,email_confirmed_at) values
 ('10000000-0000-0000-0000-000000000001','other@example.test',now()),
 ('10000000-0000-0000-0000-000000000002','Owner@example.test',null);
insert into public.pn_profiles(id,name,shop,role)
 values('10000000-0000-0000-0000-000000000002','Owner','Store','pending');
do $$begin
 assert not exists(select from public.pn_profiles where role='admin');
 assert not has_schema_privilege('anon','pn_owner','usage');
 assert not has_schema_privilege('authenticated','pn_owner','usage');
 assert not has_function_privilege('authenticated','pn_owner.claim(uuid)','execute');
 assert not has_table_privilege('authenticated','pn_owner.pending','select');
end $$;
update auth.users set email_confirmed_at=now() where email='Owner@example.test';
do $$begin
 assert (select count(*) from public.pn_profiles where role='admin' and name='Owner' and shop='Store')=1;
 assert not exists(select from pn_owner.pending);
end $$;
insert into public.pn_profiles(id, name, shop, role)
 values ('10000000-0000-0000-0000-000000000001','Applicant','Test shop','pending');
set local role authenticated;
set local request.jwt.claim.sub='10000000-0000-0000-0000-000000000002';
do $$begin
 assert public.pn_role()='admin';
 assert exists(select from public.pn_inventory());
 perform public.pn_decide('10000000-0000-0000-0000-000000000001',true);
 assert (select role from public.pn_profiles where name='Applicant')='seller';
end $$;
reset role;
update public.pn_profiles set role='customer' where name='Owner';
update auth.users set email_confirmed_at=now() where email='Owner@example.test';
do $$begin assert not exists(select from public.pn_profiles where role='admin'); end $$;
rollback;

-- A verified account that predates installation must also be covered.
begin;
alter table auth.users add column email text, add column email_confirmed_at timestamptz,
  add column deleted_at timestamptz, add column is_anonymous boolean not null default false;
insert into auth.users(id,email,email_confirmed_at) values
 ('10000000-0000-0000-0000-000000000003','owner@example.test',now());
select set_config('pn.owner_sha256',encode(sha256(convert_to('owner@example.test','UTF8')),'hex'),true);
\ir ../../supabase/002_owner.sql
do $$begin
 assert (select count(*) from public.pn_profiles where role='admin' and id='10000000-0000-0000-0000-000000000003')=1;
 assert not exists(select from pn_owner.pending);
end $$;
rollback;
