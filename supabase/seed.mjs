// Generate seed SQL from the same, reviewed catalog used by ASP.NET.
import { readFileSync } from 'node:fs'
const products=JSON.parse(readFileSync(new URL('../src/Store/wwwroot/catalog.json',import.meta.url),'utf8'))
const data=JSON.stringify(products).replaceAll("'","''")
console.log(`insert into public.pn_products (id,name,description,volume,color,category,price,stock,images,source,rating,reviews,zoom)
select id,name,description,volume,color,category,price,stock,images,source,rating,reviews,zoom
from jsonb_to_recordset('${data}'::jsonb) as p(id int,name text,description text,volume text,color text,category text,price int,stock int,images text[],source text,rating real,reviews int,zoom real)
on conflict(id) do nothing;`)
