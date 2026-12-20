SELECT 'CREATE DATABASE kutuva_payments'
WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = 'kutuva_payments')\gexec
