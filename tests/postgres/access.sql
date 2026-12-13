-- Temporary fixture, always rolled back. Never run on the live service.
begin;
alter table auth.users add column email text, add column email_confirmed_at timestamptz,
 add column deleted_at timestamptz, add column is_anonymous boolean default false,
 add column raw_user_meta_data jsonb, add column phone text, add column phone_confirmed_at timestamptz,
 add column last_sign_in_at timestamptz, add column created_at timestamptz default now();
insert into auth.users(id,email_confirmed_at)
select ('30000000-0000-0000-0000-00000000000'||i)::uuid,case when i<4 then now() end from generate_series(1,4) i;
set local pn.owner_id='30000000-0000-0000-0000-000000000001';
insert into public.pn_profiles(id,role) values(current_setting('pn.owner_id')::uuid,'admin');
\ir ../../supabase/003_access.sql
set local role authenticated;
set local request.jwt.claim.sub='30000000-0000-0000-0000-000000000001';
do $$
declare target uuid:='30000000-0000-0000-0000-000000000002';
begin
 assert public.pn_role()='super_admin';
 assert (select count(*) from public.pn_users())>=4;
 assert exists(select from public.pn_inventory());
 perform public.pn_manage(target,'customer',false,'admin',false);
 begin perform public.pn_manage(auth.uid(),'super_admin',false,'admin',true); assert false; exception when raise_exception then null; end;
 begin perform public.pn_manage(target,'admin',false,'super_admin',false); assert false; exception when raise_exception then null; end;
 begin perform public.pn_manage('30000000-0000-0000-0000-000000000004','customer',false,'admin',false); assert false; exception when raise_exception then null; end;
 perform public.pn_manage('30000000-0000-0000-0000-000000000003','customer',false,'warehouse',false);
end $$;
set local request.jwt.claim.sub='30000000-0000-0000-0000-000000000002';
do $$begin
 assert public.pn_role()='admin';
 begin perform public.pn_users(); assert false; exception when raise_exception then null; end;
 begin perform public.pn_manage('30000000-0000-0000-0000-000000000001','super_admin',false,'admin',false); assert false; exception when raise_exception then null; end;
 perform public.pn_operations('finance');
end $$;
set local request.jwt.claim.sub='30000000-0000-0000-0000-000000000003';
do $$declare qty int; oid uuid:=gen_random_uuid();
begin
 assert public.pn_role()='warehouse';
 select stock into qty from public.pn_products where id=1;
 perform public.pn_operate('stock','1','12',qty::text);
 perform public.pn_checkout(oid,jsonb_build_array(jsonb_build_object('id',1,'quantity',1,'price',(select price from public.pn_products where id=1))));
 perform public.pn_operate('pack',oid::text,'true','false');
 assert jsonb_array_length(public.pn_operations('warehouse'))>=1;
 begin perform public.pn_operations('finance'); assert false; exception when raise_exception then null; end;
 perform public.pn_cancel(oid);
end $$;
set local request.jwt.claim.sub='30000000-0000-0000-0000-000000000001';
select public.pn_manage('30000000-0000-0000-0000-000000000003','warehouse',false,'warehouse',true);
set local request.jwt.claim.sub='30000000-0000-0000-0000-000000000003';
do $$begin
 assert public.pn_role()='suspended';
 assert (select count(*) from public.pn_orders)=0;
 begin perform public.pn_profile('Test'); assert false; exception when raise_exception then null; end;
 begin perform public.pn_operate('stock','1','10','12'); assert false; exception when raise_exception then null; end;
end $$;
rollback;
