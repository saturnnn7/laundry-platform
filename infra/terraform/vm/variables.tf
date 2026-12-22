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

variable "instance_type" {
  description = "EC2 instance type of the VM."
  type        = string
  default     = "t3.small"
}

variable "root_volume_gb" {
  description = "Size of the root volume in GB."
  type        = number
  default     = 20

  validation {
    condition     = var.root_volume_gb >= 8 && var.root_volume_gb <= 40
    error_message = "root_volume_gb must be between 8 and 40."
  }
}
