data "aws_vpc" "default" {
  default = true
}

resource "aws_key_pair" "laundry" {
  key_name   = "laundry-key"
  public_key = var.ssh_public_key
}

resource "aws_security_group" "laundry" {
  name        = "laundry-sg"
  description = "SSH from the admin address, HTTP, HTTPS and MQTTS from anywhere"
  vpc_id      = data.aws_vpc.default.id
}

# Deliberately NOT open: 1883 (plain MQTT, only MQTTS on 8883 is allowed)
# and 5432 (PostgreSQL, reachable only inside the docker network).
resource "aws_vpc_security_group_ingress_rule" "ssh" {
  security_group_id = aws_security_group.laundry.id
  description       = "SSH from the admin address"
  ip_protocol       = "tcp"
  from_port         = 22
  to_port           = 22
  cidr_ipv4         = var.admin_cidr
}

resource "aws_vpc_security_group_ingress_rule" "http" {
  security_group_id = aws_security_group.laundry.id
  description       = "HTTP (certificate issuance and redirect to HTTPS)"
  ip_protocol       = "tcp"
  from_port         = 80
  to_port           = 80
  cidr_ipv4         = "0.0.0.0/0"
}

resource "aws_vpc_security_group_ingress_rule" "https" {
  security_group_id = aws_security_group.laundry.id
  description       = "HTTPS for the REST API"
  ip_protocol       = "tcp"
  from_port         = 443
  to_port           = 443
  cidr_ipv4         = "0.0.0.0/0"
}

resource "aws_vpc_security_group_ingress_rule" "mqtts" {
  security_group_id = aws_security_group.laundry.id
  description       = "MQTTS with client certificates"
  ip_protocol       = "tcp"
  from_port         = 8883
  to_port           = 8883
  cidr_ipv4         = "0.0.0.0/0"
}

# All outbound traffic: package install, image pulls, certificate
# issuance and DuckDNS updates.
resource "aws_vpc_security_group_egress_rule" "all" {
  security_group_id = aws_security_group.laundry.id
  description       = "All outbound traffic"
  ip_protocol       = "-1"
  cidr_ipv4         = "0.0.0.0/0"
}
