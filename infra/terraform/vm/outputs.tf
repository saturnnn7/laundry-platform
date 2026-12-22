output "security_group_id" {
  description = "ID of the laundry security group."
  value       = aws_security_group.laundry.id
}

output "key_pair_name" {
  description = "Name of the SSH key pair."
  value       = aws_key_pair.laundry.key_name
}

output "instance_id" {
  description = "ID of the VM."
  value       = aws_instance.laundry.id
}

output "public_ip" {
  description = "Elastic IP of the VM."
  value       = aws_eip.laundry.public_ip
}

output "public_dns" {
  description = "Public DNS name of the Elastic IP."
  value       = aws_eip.laundry.public_dns
}

output "ssh_command" {
  description = "Command to log in to the VM."
  value       = "ssh -i ~/.ssh/laundry-aws ubuntu@${aws_eip.laundry.public_ip}"
}
