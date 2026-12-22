# Terraform (AWS)

Commands are for PowerShell and run from the repo root.

## 1. What this creates

Two folders, applied in this order:

1. `budget/`: a monthly cost budget with email alerts at 50, 80 and 100 percent of the limit
   (actual) and 100 percent (forecast). Create it first, so a cost alarm exists before any other
   resource.
2. `vm/`: a key pair, a security group, one Ubuntu 24.04 VM (`laundry-vm`) in the default VPC of
   `eu-north-1`, and an Elastic IP. On first boot the VM installs Docker and the compose plugin.

The folders have separate local state on purpose. Destroying the VM must never delete the alarm.

Open ports: 22 (only from `admin_cidr`), 80, 443 and 8883. Ports 1883 and 5432 are never opened.

## 2. Prerequisites

- AWS CLI 2.32 or newer, and Terraform 1.6 or newer.
- A login: `aws login`. The account and the session stay in the AWS CLI cache. There are no AWS
  access keys in any file of this repo.
- Region `eu-north-1` (the default of both folders).
- An ed25519 key pair. The private key stays on your PC; the public key line goes into
  `terraform.tfvars`.

## 3. Apply

Budget first:

```powershell
cd infra\terraform\budget
Copy-Item terraform.tfvars.example terraform.tfvars
# edit terraform.tfvars: notification_emails, monthly_limit_usd
terraform init
terraform plan -out budget.tfplan
terraform apply budget.tfplan
```

AWS sends a confirmation email to each address. Open the link in the message, or the alerts are
not delivered.

Then the VM, the same way:

```powershell
cd ..\vm
Copy-Item terraform.tfvars.example terraform.tfvars
# edit terraform.tfvars: admin_cidr (your address as x.x.x.x/32), ssh_public_key
terraform init
terraform plan -out vm.tfplan
terraform apply vm.tfplan
```

Run `terraform plan` once more in each folder. It must say "No changes". Delete the `*.tfplan`
files after use.

## 4. Connect

```powershell
terraform output ssh_command
ssh -i ~/.ssh/laundry-aws ubuntu@<public_ip>
```

The first boot takes a few minutes. Check it on the VM:

```bash
test -f /var/lib/laundry-bootstrap.done && echo done
docker compose version
sudo tail -n 50 /var/log/laundry-bootstrap.log
```

The group change for `docker` applies to a new login, so log out and in again before you run
`docker` without sudo.

## 5. Destroy

The VM folder first:

```powershell
cd infra\terraform\vm
terraform destroy
```

The budget folder last, and only on purpose:

```powershell
cd ..\budget
terraform destroy
```

If you only stop the VM, these stay and keep costing money: the root volume, and the public IPv4
address (the Elastic IP is billed also when it is not in use).

## 6. Costs

Per month, about, in USD:

| Item | Cost |
|---|---|
| t3.small | 15.8 |
| public IPv4 address | 3.7 |
| 20 GB gp3 volume | 1.8 |
| Total | about 21 |

The budget alarm is free. Stopping the VM saves only the compute part. Credits pay the bill, but
the alarm counts the cost before credits (`include_credit = false`), so it still fires.

## 7. Secrets and where they are

| What | Where | Rule |
|---|---|---|
| `terraform.tfvars` (emails, your address, public key line) | in each folder | git-ignored |
| `terraform.tfstate` and `.terraform` (local state) | in each folder | git-ignored; back it up outside the repo |
| `*.tfplan` | in each folder | git-ignored; delete after use |
| SSH private key | `~/.ssh/laundry-aws` | never leaves the PC |
| `aws login` cache | `%USERPROFILE%\.aws\login\cache` | outside the repo |
| DuckDNS token | your DuckDNS account | keep secret, never in a file of the repo |
| `certs\` and every `*.key` | repo root `certs\` | git-ignored |

None of these is ever committed. This repository is public.

## 8. If your home IP changes

SSH stops working. Change `admin_cidr` in `vm/terraform.tfvars`, then run plan and apply as in
section 3. Only the SSH rule changes.

## 9. DuckDNS (manual)

1. Create the name `<name>` at duckdns.org.
2. Set it to the Elastic IP: `terraform output public_ip` in the `vm` folder.
3. Keep the token secret.
4. Check:

```powershell
nslookup <name>.duckdns.org
```

The answer must be `<public_ip>`.

## 10. Broker certificate for the DuckDNS name

The broker certificate needs the DuckDNS name as a DNS name. `gen-certs` never overwrites, so
delete the old broker certificate first:

```powershell
Remove-Item certs\mosquitto.crt, certs\mosquitto.key
.\tools\gen-certs.ps1 -ExtraDns <name>.duckdns.org
docker compose -f infra/compose/compose.yaml restart mosquitto
```

The CA and the device certificates stay unchanged. From then on, pass the same `-ExtraDns` on
every run.

Copy these files to the VM: `ca.crt`, `mosquitto.crt`, `mosquitto.key`, and the backend
certificate and key (`backend.crt`, `backend.key`). They never go into an image or into git. On
the VM the broker key must belong to the broker user (uid 1883):

```bash
sudo chown 1883:1883 mosquitto.key
sudo chmod 600 mosquitto.key
```

A device needs the right time (SNTP) to check certificate dates.

## 11. Check the firewall from outside

Do this before the stack runs. On the VM, start a throwaway listener for one port:

```bash
sudo python3 -m http.server <port>
```

Stop it with Ctrl+C. From the PC:

```powershell
Test-NetConnection <name>.duckdns.org -Port <port>
```

Do it for each port. Expected: 80, 443 and 8883 succeed. 1883 and 5432 fail after a timeout. A
closed AWS port gives no answer, so the failure is a timeout, not an immediate refusal.

## 12. State backup

The Terraform state is local and git-ignored, and it is the only record of what exists in AWS.
Keep two copies outside the repo:

- `%USERPROFILE%\Documents\laundry-tfstate\budget`
- `%USERPROFILE%\Documents\laundry-tfstate\vm`

Check that both exist and that `terraform.tfstate` in each is recent:

```powershell
Get-ChildItem "$env:USERPROFILE\Documents\laundry-tfstate" -Recurse -Filter terraform.tfstate | Select-Object FullName, LastWriteTime
```

Refresh the copy after every apply:

```powershell
Copy-Item infra\terraform\budget\terraform.tfstate "$env:USERPROFILE\Documents\laundry-tfstate\budget\" -Force
Copy-Item infra\terraform\vm\terraform.tfstate "$env:USERPROFILE\Documents\laundry-tfstate\vm\" -Force
```
