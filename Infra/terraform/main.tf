terraform {
  required_version = ">= 1.6"
  required_providers {
    kubernetes = {
      source  = "hashicorp/kubernetes"
      version = "~> 2.36.0"
    }
  }
}

variable "kubeconfig" {
  type    = string
  default = "~/.kube/config"
}
variable "context" {
  type        = string
  description = "Existing Kubernetes context. Namespace pulse and Secret pulse-runtime must exist."
}
variable "image" {
  type        = string
  description = "Published Pulse linux/amd64 image pinned by digest"
  validation {
    condition     = can(regex("^.+@sha256:[0-9a-f]{64}$", var.image))
    error_message = "Pass an immutable image digest."
  }
}
provider "kubernetes" {
  config_path    = pathexpand(var.kubeconfig)
  config_context = var.context
}

locals {
  collector = file("${path.module}/../deploy/collector.yaml")
  manifests = {
    for name in ["api", "collector-deployment", "api-service", "collector-service", "collector-network"] :
    name => yamldecode(replace(file("${path.module}/../deploy/${name}.yaml"), "pulse:local", var.image))
  }
}

resource "kubernetes_config_map_v1" "collector" {
  metadata {
    name      = "pulse-collector"
    namespace = "pulse"
  }
  data = { "collector.yaml" = local.collector }
}

resource "kubernetes_manifest" "pulse" {
  for_each   = local.manifests
  manifest   = each.value
  depends_on = [kubernetes_config_map_v1.collector]
}
