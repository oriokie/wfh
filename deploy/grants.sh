#!/bin/bash
# Runs once inside the MariaDB container after the schema loads. The application account can
# append to audit history but never change or delete it, and cannot alter the schema.
set -euo pipefail
sql() { MYSQL_PWD="$MARIADB_ROOT_PASSWORD" mariadb -uroot -N workforce; }
{
  echo "CREATE USER 'workforce'@'%' IDENTIFIED BY '$WORKFORCE_DB_PASSWORD';"
  for table in $(sql <<<'SHOW TABLES'); do
    rights='SELECT, INSERT, UPDATE, DELETE'
    [[ "$table" != History ]] || rights='SELECT, INSERT'
    echo "GRANT $rights ON workforce.\`$table\` TO 'workforce'@'%';"
  done
} | sql
