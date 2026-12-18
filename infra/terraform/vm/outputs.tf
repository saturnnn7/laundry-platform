output "security_group_id" {
  description = "ID of the laundry security group."
  value       = aws_security_group.laundry.id
}

output "key_pair_name" {
  description = "Name of the SSH key pair."
  value       = aws_key_pair.laundry.key_name
}
