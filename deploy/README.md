# Deploy with Docker, nginx and MariaDB

This installs Workforce at `https://wfh.oriokie.com` as its own Docker Compose project with its own MariaDB container. Only the web port is published, on `127.0.0.1`. GitHub Actions builds the image from `main` after the checks pass, so the server never compiles anything. To use another domain, change `DOMAIN` in `deploy/.env`.

The server needs root access, Docker with the compose plugin, nginx 1.25.1 or later, certbot and about 1 GB of available memory.

## 1. Point DNS at the server

Add an A record for `wfh` with the server's address. In Cloudflare, use **DNS only**, so certbot can validate the name.

## 2. Install

```sh
git clone https://github.com/oriokie/wfh /home/oriokie/apps/workforce
cd /home/oriokie/apps/workforce
bash deploy/install.sh
```

The first run creates `deploy/.env` and stops. Set `FIRST_ADMIN` in that file to your email address, then run:

```sh
bash deploy/install.sh
bash deploy/nginx-setup.sh
```

If pulling the image is denied, the package is private. Run `docker login ghcr.io` with a token that has `read:packages`, or make the package public in its GitHub settings. If certbot has no account on this server, set `CERTBOT_EMAIL` for `nginx-setup.sh`.

Create a link to choose your password, and open it within 24 hours:

```sh
docker exec workforce-web dotnet Workforce.dll --sign-in-link you@example.com
```

Run the same command if an administrator is ever locked out. Both units start inactive with no staff or leave balances. Continue with [Configure and reconcile](../OPERATIONS.md#configure-and-reconcile).

## Give people access

Under **Settings → People**, add the employee with their email address and save. Then select **Create sign-in link** and send them the link privately. It works once, expires after 24 hours and lets them choose a password. Workforce sends no email itself, so a forgotten password also needs a new link.

Ten wrong passwords lock an account for 15 minutes. A new password, a changed email address or a deactivated account ends that person's sessions.

## Add Microsoft Entra sign-in · optional

This adds a **Sign in with Microsoft** button beside the email form. You can do it at any time.

In the [Entra admin center](https://entra.microsoft.com), open **App registrations → New registration**:

1. Choose accounts in this organizational directory only.
2. Add the **Web** redirect URI `https://wfh.oriokie.com/signin-oidc`.
3. After creating it, add a second redirect URI under **Authentication**: `https://wfh.oriokie.com/signout-callback-oidc`.
4. Under **Certificates & secrets**, create a client secret and copy its **Value**. Note when it expires.
5. Put the tenant ID and client ID from **Overview**, and the secret, in `deploy/.env`. Run `bash deploy/install.sh` again.
6. Under **Settings → People**, enter each employee's **Object ID** from Entra's **Users** page.

Set `EMAIL_SIGN_IN=false` to allow Microsoft accounts only. Give an administrator an Object ID first.

## Update

The running container cannot rebuild itself. Install the host updater once:

```sh
cd /home/oriokie/apps/workforce
bash deploy/install-updater.sh
docker compose -f deploy/docker-compose.yml up -d
```

An administrator then opens **Settings → Update app**. The app writes a request file into `deploy/var/update`, which is mounted at `/updates`. A systemd path unit runs `deploy/update-app.sh`, which:

1. `git pull --ff-only` in `/home/oriokie/apps/workforce`
2. Builds `deploy/Dockerfile` locally, because this server cannot pull the private GHCR image
3. Tags the new image `ghcr.io/oriokie/wfh:latest` and keeps the previous image as `ghcr.io/oriokie/wfh:rollback`
4. Runs `docker compose up -d` in `deploy/`

The updater never edits `deploy/.env` or the untracked `deploy/docker-compose.override.yml`. The settings page shows the running git SHA, whether `main` has moved, the last result and a log tail, and it can roll back to the previous image.

Startup adds any new columns to the existing MariaDB database. The first-install SQL script is only for an empty volume.

Manual update, if the button is unavailable:

```sh
cd /home/oriokie/apps/workforce && git pull --ff-only && bash deploy/update-app.sh
```

Write `{"action":"update"}` to `deploy/var/update/request.json` first if you run the script by hand.

## Back up

Back up the database, the signing keys and `deploy/.env` together, and copy them off the server. They contain personnel data and credentials.

```sh
umask 077
docker exec workforce-db sh -c 'MYSQL_PWD=$MARIADB_ROOT_PASSWORD mariadb-dump -uroot --single-transaction workforce' > workforce.sql
docker cp workforce-web:/home/app/.aspnet/DataProtection-Keys ./keys
```

`docker compose down -v` deletes the database. Use `docker compose stop` in `deploy/` to stop the app.
