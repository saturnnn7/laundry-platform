variable "region" {
  description = "AWS region for the provider."
  type        = string
  default     = "eu-north-1"
}

variable "admin_cidr" {
  description = "CIDR allowed to use SSH, for example your own address as x.x.x.x/32."
  type        = string

  validation {
    condition     = can(cidrhost(var.admin_cidr, 0)) && var.admin_cidr != "0.0.0.0/0"
    error_message = "admin_cidr must be a valid CIDR block and must not be 0.0.0.0/0."
  }
}

variable "ssh_public_key" {
  description = "One SSH public key line for the VM key pair."
  type        = string

  validation {
    condition     = startswith(var.ssh_public_key, "ssh-ed25519 ") || startswith(var.ssh_public_key, "ssh-rsa ")
    error_message = "ssh_public_key must start with \"ssh-ed25519 \" or \"ssh-rsa \"."
  }
}
