# Staging operations

## Runtime

The `development` branch deploys the frontend and backend to the staging host through the
self-hosted GitHub Actions runners. The public endpoints are:

- `https://bandup.fpna.ir`
- `https://api.bandup.fpna.ir`
- `https://api.bandup.fpna.ir/health`
- `https://api.bandup.fpna.ir/swagger`

Do not store production or staging credentials in this repository. Runtime values belong in
the GitHub `staging` Environment or the host's protected `infra/env/prod.env` file.

## Host baseline

The host firewall permits only SSH and the two ports consumed by the external edge proxy:

```bash
sudo ufw default deny incoming
sudo ufw default allow outgoing
sudo ufw allow 22/tcp comment SSH
sudo ufw allow 3000/tcp comment BandUp-frontend
sudo ufw allow 8000/tcp comment BandUp-API
sudo ufw enable
```

Install the SSH drop-in and validate it before reloading the daemon:

```bash
sudo install -m 0644 infra/ssh/99-bandup-hardening.conf /etc/ssh/sshd_config.d/
sudo sshd -t
sudo systemctl reload ssh
```

Password authentication intentionally remains enabled until all team members have working SSH
keys. After that migration, add `PasswordAuthentication no` and verify a second key-based
session before closing the original session. Keep `infra/env/prod.env` mode `0600`.

## Email delivery

The backend CD workflow reads these values from the GitHub `staging` Environment:

- variable `EMAIL_PROVIDER` (`Resend` after the domain is verified)
- variable `EMAIL_FROM_EMAIL` (for example `otp@notify.bandup.fpna.ir`)
- secret `EMAIL_RESEND_API_KEY`

If they are absent, staging keeps the safe `InMemory` provider. Add the Resend DNS records and
wait for domain verification before enabling `EMAIL_PROVIDER=Resend`.

## Database backups

Install the provided systemd units on the host:

```bash
sudo install -m 0755 infra/scripts/backup-postgres.sh /usr/local/sbin/bandup-backup-postgres
sudo install -m 0644 infra/systemd/bandup-db-backup.service /etc/systemd/system/
sudo install -m 0644 infra/systemd/bandup-db-backup.timer /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now bandup-db-backup.timer
sudo systemctl start bandup-db-backup.service
```

Backups are PostgreSQL custom-format dumps stored in
`/home/fpna/backups/bandup-postgres`. The service validates every dump with `pg_restore --list`
and removes files older than seven days. A restore should always target a separate database
first:

```bash
docker exec bandup-prod-db-1 createdb -U bandup bandup_restore_test
docker exec -i bandup-prod-db-1 pg_restore -U bandup -d bandup_restore_test --no-owner < backup.dump
```

## Routine checks

```bash
docker compose --env-file infra/env/prod.env \
  -f infra/docker/docker-compose.prod.yml \
  -f infra/docker/docker-compose.staging.yml ps
curl --fail https://api.bandup.fpna.ir/health
systemctl status bandup-db-backup.timer
journalctl -u bandup-db-backup.service
```
