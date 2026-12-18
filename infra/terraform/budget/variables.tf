variable "region" {
  description = "AWS region for the provider."
  type        = string
  default     = "eu-north-1"
}

variable "monthly_limit_usd" {
  description = "Monthly cost limit in USD."
  type        = number
  default     = 30
}

variable "notification_emails" {
  description = "Email addresses that receive the budget alerts."
  type        = list(string)
  sensitive   = true
}
