-- Apply within a transaction after SET LOCAL pn.owner_id to the verified admin UUID.
alter table public.pn_profiles drop constraint pn_profiles_role_check,
 add constraint pn_profiles_role_check check(role in ('customer','pending','seller','admin','warehouse','finance','support','super_admin')),
 add column suspended boolean not null default false,
 add column test_account boolean not null default false,
 add constraint pn_owner_active check (role <> 'super_admin' or (not suspended and not test_account));
create unique index pn_one_super_admin on public.pn_profiles(role) where role='super_admin';
do $$
begin
 update public.pn_profiles p set role='super_admin' from auth.users u
 where u.id=p.id and p.id=current_setting('pn.owner_id')::uuid and p.role='admin'
 and u.email_confirmed_at is not null and u.deleted_at is null and not u.is_anonymous;
 if not found then raise exception 'Verified owner required'; end if;
end $$;

create or replace function public.pn_role() returns text language sql stable security definer set search_path=''
as $$ select coalesce((select case when suspended then 'suspended' else role end
 from public.pn_profiles where id=auth.uid()),'customer') $$;
alter policy pn_my_profile on public.pn_profiles using (
 id=(select auth.uid()) or (role='pending' and not suspended and (select public.pn_role()) in ('admin','super_admin')));
alter policy pn_my_orders on public.pn_orders using (owner=(select auth.uid()) and (select public.pn_role())<>'suspended');
alter policy pn_image_insert on storage.objects with check (
 bucket_id='pn-products' and split_part(name,'/',1)=(select auth.uid())::text
 and name ~ '^[0-9a-f-]{36}/[0-9a-f-]{36}[.]jpg$' and (select public.pn_role()) in ('seller','admin','super_admin')
);

create schema pn_internal;
revoke all on schema pn_internal from public,anon,authenticated;
create table pn_internal.role_history (
 actor uuid not null, account uuid not null, previous_role text, new_role text,
 suspended boolean, changed timestamptz not null default now()
);
revoke all on pn_internal.role_history from public,anon,authenticated;

-- Keep existing checkout, cancellation and profile semantics, including their stock locks.
alter function public.pn_profile(text,text) set schema pn_internal;
revoke all on function pn_internal.pn_profile(text,text) from public,anon,authenticated;
create function public.pn_profile(display_name text, shop_name text default null) returns void language plpgsql security definer set search_path='' as $$
begin
 if public.pn_role()='suspended' then raise exception 'Hesap askıda'; end if;
 perform pn_internal.pn_profile(display_name,shop_name);
end $$;
alter function public.pn_checkout(uuid,jsonb) set schema pn_internal;
revoke all on function pn_internal.pn_checkout(uuid,jsonb) from public,anon,authenticated;
create function public.pn_checkout(request_id uuid, items jsonb) returns void language plpgsql security definer set search_path='' as $$
begin
 if public.pn_role()='suspended' then raise exception 'Hesap askıda'; end if;
 perform pn_internal.pn_checkout(request_id,items);
end $$;
alter function public.pn_cancel(uuid) set schema pn_internal;
revoke all on function pn_internal.pn_cancel(uuid) from public,anon,authenticated;
create function public.pn_cancel(request_id uuid) returns void language plpgsql security definer set search_path='' as $$
begin
 if public.pn_role()='suspended' then raise exception 'Hesap askıda'; end if;
 perform pn_internal.pn_cancel(request_id);
end $$;

create or replace function public.pn_decide(applicant uuid, approve boolean)
returns void language plpgsql security definer set search_path='' as $$
declare target_role text:=case when approve then 'seller' else 'customer' end;
begin
 if public.pn_role() not in ('admin','super_admin') then raise exception 'Yetki gerekli'; end if;
 update public.pn_profiles set role=target_role where id=applicant and role='pending' and not suspended;
 if not found then raise exception 'Başvuru bulunamadı'; end if;
 insert into pn_internal.role_history(actor,account,previous_role,new_role,suspended)
 values(auth.uid(),applicant,'pending',target_role,false);
end $$;
create or replace function public.pn_inventory() returns setof public.pn_products language sql stable security definer set search_path=''
as $$ select * from public.pn_products
 where public.pn_role() in ('admin','super_admin') or (seller=auth.uid() and public.pn_role()='seller') order by id desc $$;
create or replace function public.pn_save(item jsonb) returns integer language plpgsql security definer set search_path='' as $$
declare
 product_id integer:=(item->>'id')::int;
 photo text:=item->>'image';
 staff text:=public.pn_role();
begin
 if staff not in ('seller','admin','super_admin') then raise exception 'Yetki gerekli'; end if;
 if (item->>'stock')::int>99999 then raise exception 'Stok geçersiz'; end if;
 if photo is not null and (photo !~ '^[0-9a-f-]{36}/[0-9a-f-]{36}[.]jpg$'
   or split_part(photo,'/',1)<>auth.uid()::text
   or not exists(select 1 from storage.objects where bucket_id='pn-products' and name=photo))
 then raise exception 'Fotoğraf bulunamadı'; end if;
 if product_id=0 then
   if photo is null then raise exception 'Fotoğraf gerekli'; end if;
   insert into public.pn_products(seller,name,description,volume,color,category,price,stock,active,images)
   values(auth.uid(),item->>'name',item->>'description',item->>'volume',item->>'color',item->>'category',
    (item->>'price')::int,(item->>'stock')::int,(item->>'active')::boolean,array[photo]) returning id into product_id;
 else
   update public.pn_products set name=item->>'name',description=item->>'description',volume=item->>'volume',
    color=item->>'color',category=item->>'category',price=(item->>'price')::int,stock=(item->>'stock')::int,
    active=(item->>'active')::boolean,images=case when photo is null then images else array[photo] end,
    source=case when photo is null then source else '' end, zoom=case when photo is null then zoom else 1 end,
    reviews=case when photo is null then reviews else 0 end, rating=case when photo is null then rating else 0 end
   where id=product_id and (staff in ('admin','super_admin') or seller=auth.uid()) and stock=(item->>'previousStock')::int;
   if not found then raise exception 'Yetki veya stok değişti'; end if;
 end if;
 return product_id;
end $$;


create function public.pn_users() returns table (
 id uuid,name text,email text,phone text,shop text,role text,suspended boolean,test_account boolean,
 confirmed boolean,registered timestamptz,last_login timestamptz
) language plpgsql stable security definer set search_path='' as $$
begin
 if public.pn_role()<>'super_admin' then raise exception 'Yetki gerekli'; end if;
 return query select u.id,coalesce(nullif(p.name,''),left(u.raw_user_meta_data->>'full_name',60),''),
 u.email::text,u.phone::text,coalesce(p.shop,''),coalesce(p.role,'customer'),coalesce(p.suspended,false),
 coalesce(p.test_account,false),u.email_confirmed_at is not null or u.phone_confirmed_at is not null,
 u.created_at,u.last_sign_in_at from auth.users u left join public.pn_profiles p on p.id=u.id
 where u.deleted_at is null and not u.is_anonymous order by (u.id=auth.uid()) desc,u.created_at desc;
end $$;

create function public.pn_manage(account uuid,expected_role text,expected_suspended boolean,new_role text,new_suspended boolean)
returns void language plpgsql security definer set search_path='' as $$
declare prev public.pn_profiles; verified boolean;
begin
 if public.pn_role()<>'super_admin' or account=auth.uid() or new_role is null or new_suspended is null
 or new_role not in ('customer','seller','admin','warehouse','finance','support','pending')
 then raise exception 'Bu değişiklik yapılamaz'; end if;
 select email_confirmed_at is not null or phone_confirmed_at is not null into verified
 from auth.users where id=account and deleted_at is null and not is_anonymous;
 if not found then raise exception 'Hesap bulunamadı'; end if;
 insert into public.pn_profiles(id) values(account) on conflict(id) do nothing;
 select * into prev from public.pn_profiles where id=account for update;
 if prev.role='super_admin' or prev.role is distinct from expected_role or prev.suspended is distinct from expected_suspended
 then raise exception 'Hesap değişti. Listeyi yenileyin.'; end if;
 if new_role<>prev.role and (new_role='pending' or (not verified and new_role<>'customer'))
 then raise exception 'Yetki için doğrulanmış hesap gerekli'; end if;
 update public.pn_profiles set role=new_role,suspended=new_suspended where id=account;
 insert into pn_internal.role_history(actor,account,previous_role,new_role,suspended)
 values(auth.uid(),account,prev.role,new_role,new_suspended);
end $$;

alter table public.pn_orders add column packed boolean not null default false;
create table pn_internal.notes(order_id uuid primary key references public.pn_orders(id), note text, actor uuid);
revoke all on pn_internal.notes from public,anon,authenticated;
create function public.pn_operations(area text) returns jsonb language plpgsql stable security definer set search_path='' as $$
begin
 if area is null or area not in ('warehouse','finance','support') or public.pn_role() not in (area,'admin','super_admin')
 then raise exception 'Yetki gerekli'; end if;
 if area='finance' then
   return (select coalesce(jsonb_agg(to_jsonb(d) order by d.day desc),'[]') from
    (select (created at time zone 'Europe/Istanbul')::date as day,count(*) as orders,count(*) filter(where cancelled) as cancelled,
      coalesce(sum(total) filter(where not cancelled),0) as total,coalesce(sum(shipping) filter(where not cancelled),0) as shipping
     from public.pn_orders group by 1) d);
 end if;
 return (select coalesce(jsonb_agg(jsonb_build_object('id',o.id,'created',o.created,'cancelled',o.cancelled,'packed',o.packed,
   'note',case when area='support' then n.note end,'lines',(select jsonb_agg(jsonb_build_object('name',p.name,'quantity',x.quantity))
   from jsonb_to_recordset(o.lines) as x(id int,quantity int) left join public.pn_products p on p.id=x.id))
   order by o.created desc),'[]') from public.pn_orders o left join pn_internal.notes n on n.order_id=o.id
   where area='support' or not o.cancelled);
end $$;
create function public.pn_operate(area text, item text, val text, previous text) returns void
language plpgsql security definer set search_path='' as $$
declare staff text:=public.pn_role();
begin
 if area='stock' and staff in ('warehouse','admin','super_admin') then
  update public.pn_products set stock=val::int where id=item::int and active and stock=previous::int and val::int between 0 and 99999;
 elsif area='pack' and staff in ('warehouse','admin','super_admin') then
  update public.pn_orders set packed=val::boolean where id=item::uuid and not cancelled and packed=previous::boolean;
 elsif area='support' and staff in ('support','admin','super_admin') and length(trim(val)) between 1 and 500 then
  insert into pn_internal.notes(order_id,note,actor) values(item::uuid,trim(val),auth.uid())
  on conflict(order_id) do update set note=excluded.note,actor=excluded.actor where pn_internal.notes.note=previous;
 else raise exception 'İşleme izin verilmedi'; end if;
 if not found then raise exception 'Kayıt değişti, sayfayı yenileyin.'; end if;
end $$;
revoke all on function public.pn_profile(text,text) from public,anon;
grant execute on function public.pn_profile(text,text) to authenticated;
revoke all on function public.pn_checkout(uuid,jsonb) from public,anon;
grant execute on function public.pn_checkout(uuid,jsonb) to authenticated;
revoke all on function public.pn_cancel(uuid) from public,anon;
grant execute on function public.pn_cancel(uuid) to authenticated;
revoke all on function public.pn_users() from public,anon;
grant execute on function public.pn_users() to authenticated;
revoke all on function public.pn_manage(uuid,text,boolean,text,boolean) from public,anon;
grant execute on function public.pn_manage(uuid,text,boolean,text,boolean) to authenticated;
revoke all on function public.pn_operations(text) from public,anon;
grant execute on function public.pn_operations(text) to authenticated;
revoke all on function public.pn_operate(text,text,text,text) from public,anon;
grant execute on function public.pn_operate(text,text,text,text) to authenticated;
notify pgrst, 'reload schema';
