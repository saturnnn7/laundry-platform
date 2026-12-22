data "aws_ami" "ubuntu" {
  most_recent = true
  owners      = ["099720109477"]

  filter {
    name   = "name"
    values = ["ubuntu/images/hvm-ssd-gp3/ubuntu-noble-24.04-amd64-server-*"]
  }

  filter {
    name   = "virtualization-type"
    values = ["hvm"]
  }
}

resource "aws_instance" "laundry" {
  ami                    = data.aws_ami.ubuntu.id
  instance_type          = var.instance_type
  key_name               = aws_key_pair.laundry.key_name
  vpc_security_group_ids = [aws_security_group.laundry.id]
  user_data              = file("${path.module}/user_data.sh")

  root_block_device {
    volume_type           = "gp3"
    volume_size           = var.root_volume_gb
    encrypted             = true
    delete_on_termination = true
  }

  # IMDSv2 only.
  metadata_options {
    http_tokens   = "required"
    http_endpoint = "enabled"
  }

  tags = {
    Name = "laundry-vm"
  }

  # A newer image or an edited script must not replace a running VM.
  # The script runs only on first boot.
  lifecycle {
    ignore_changes = [ami, user_data]
  }
}

resource "aws_eip" "laundry" {
  domain   = "vpc"
  instance = aws_instance.laundry.id

  tags = {
    Name = "laundry-eip"
  }
}
