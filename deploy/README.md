# Deploy with Docker, nginx and MariaDB

This installs Workforce at `https://wfh.oriokie.com` as its own Docker Compose project with its own MariaDB container. Only the web port is published, on `127.0.0.1`. GitHub Actions builds the image from `main` after the checks pass, so the server never compiles anything. To use another domain, change `DOMAIN` in `deploy/.env`.

The server needs root access, Docker with the compose plugin, nginx 1.25.1 or later, certbot and about 1 GB of available memory.

## 1. Register the app in Microsoft Entra

In the [Entra admin center](https://entra.microsoft.com), open **App registrations → New registration**:

1. Choose accounts in this organizational directory only.
2. Add the **Web** redirect URI `https://wfh.oriokie.com/signin-oidc`.
3. After creating it, add a second redirect URI under **Authentication**: `https://wfh.oriokie.com/signout-callback-oidc`.
4. Under **Certificates & secrets**, create a client secret and copy its **Value**. Note when it expires.
5. Copy the tenant ID and client ID from **Overview**, and your own **Object ID** from **Users**.

## 2. Point DNS at the server

Add an A record for `wfh` with the server's address. In Cloudflare, use **DNS only**, so certbot can validate the name.

## 3. Install

```sh
git clone https://github.com/oriokie/wfh /home/oriokie/apps/workforce
cd /home/oriokie/apps/workforce
bash deploy/install.sh
```

The first run creates `deploy/.env` and stops to ask for the Entra values. Edit that file, then run it again:

```sh
bash deploy/install.sh
bash deploy/nginx-setup.sh
```

If pulling the image is denied, the package is private. Run `docker login ghcr.io` with a token that has `read:packages`, or make the package public in its GitHub settings. If certbot has no account on this server, set `CERTBOT_EMAIL` for `nginx-setup.sh`.

Sign in with the account whose Object ID is in `FIRST_ADMIN`. Then clear that value and run `install.sh` again. Both units start inactive with no staff or leave balances. Continue with [Configure and reconcile](../OPERATIONS.md#configure-and-reconcile).

## Update

```sh
cd /home/oriokie/apps/workforce && git pull && bash deploy/install.sh
```

The database script runs only on first install. A later release that changes the schema will need its own migration first.

## Back up

Back up the database, the signing keys and `deploy/.env` together, and copy them off the server. They contain personnel data and credentials.

```sh
umask 077
docker exec workforce-db sh -c 'MYSQL_PWD=$MARIADB_ROOT_PASSWORD mariadb-dump -uroot --single-transaction workforce' > workforce.sql
docker cp workforce-web:/home/app/.aspnet/DataProtection-Keys ./keys
```

`docker compose down -v` deletes the database. Use `docker compose stop` in `deploy/` to stop the app.
