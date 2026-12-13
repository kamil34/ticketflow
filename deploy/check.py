#!/usr/bin/env python3
"""Builds the deployment files offline and checks who gets which secret.

Needs bicep, docker compose and kustomize (or kubectl) on the PATH; no cloud account and no cluster.
Usage: python3 deploy/check.py
"""

import json
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
MAIN = ROOT / "deploy/azure/main.bicep"
OWNER_SECRET = "ticketflow-db-owner"
APP_ACCOUNT = "ticketflow_app"

problems = []


def check(ok, message):
    if not ok:
        problems.append(message)


def run(*command, **env):
    result = subprocess.run(command, cwd=ROOT, capture_output=True, text=True, env={**os.environ, **env})
    if result.returncode != 0:
        sys.exit(f"{' '.join(map(str, command))} failed:\n{result.stdout}{result.stderr}")
    if "Warning" in result.stderr:
        problems.append(f"{command[0]}: {result.stderr.strip()}")
    return result.stdout


# ---------- Azure ----------

def resources_of(template):
    resources = template["resources"]
    return list(resources.values()) if isinstance(resources, dict) else resources


def secrets_behind(expression, variables):
    """Keys of kvRef an expression ends up using, following the template's variables."""
    found = set(re.findall(r"variables\('kvRef'\)\.(\w+)", expression))
    for name in set(re.findall(r"variables\('(\w+)'\)", expression)) - {"kvRef"}:
        found |= secrets_behind(json.dumps(variables[name]), variables)
    return found


def check_azure():
    run("bicep", "lint", MAIN)
    template = json.loads(run("bicep", "build", MAIN, "--stdout"))
    run("bicep", "build-params", MAIN.with_suffix(".bicepparam"), "--stdout",
        POSTGRES_ADMIN_PASSWORD="offline-offline", POSTGRES_APP_PASSWORD="offline-offline",
        RABBITMQ_PASSWORD="offline-offline", JWT_SIGNING_KEY="offline-" * 5, TICKETS_SIGNING_KEY="offline-" * 5)

    readers = {}
    for resource in resources_of(template):
        properties = resource.get("properties", {})
        parameters = properties.get("parameters", {})
        name = resource["name"]
        if "secretNames" in parameters:
            for key in secrets_behind(json.dumps(parameters["secretNames"]), template["variables"]):
                readers.setdefault(key, set()).add(name.removesuffix("Identity"))
        if "identityId" in parameters:
            check(f"{name}Identity" in json.dumps(parameters["identityId"]), f"azure: {name} doesn't use its own identity")
        for inner in resources_of(properties.get("template", {"resources": []})):
            if inner["type"] == "Microsoft.Authorization/roleAssignments":
                check("vaults/secrets" in inner.get("scope", "") or "/secrets/" in inner.get("scope", ""),
                      f"azure: {name} assigns a role on more than one secret")

    worker = next(r for r in resources_of(template) if r["name"] == "worker")
    check("App__PublicWebUrl" in json.dumps(worker), "azure: links in e-mails would lead to localhost")

    for secret, allowed in {
        "postgresOwner": {"migrationJob"},
        "postgresAppPassword": {"migrationJob"},
        "postgres": {"api", "worker"},
        "jwt": {"api", "migrationJob"},
        "tickets": {"api", "migrationJob"},
        "stripeWebhook": {"api"},
    }.items():
        check(readers.get(secret) == allowed,
              f"azure: {secret} is readable by {sorted(readers.get(secret, []))}, expected {sorted(allowed)}")


# ---------- Kubernetes ----------

def check_kubernetes():
    build = ["kustomize", "build"] if shutil.which("kustomize") else ["kubectl", "kustomize"]
    documents = {}
    for text in run(*build, "deploy/k8s").split("\n---\n"):
        kind = re.search(r"^kind: (\w+)", text, re.M).group(1)
        name = re.search(r"^metadata:\n(?:  .*\n)*?  name: (\S+)", text, re.M).group(1)
        documents[kind, name] = text

    users = {key for key, text in documents.items() if OWNER_SECRET in text and key[0] != "Secret"}
    expected = {("Job", "db-migrate"), ("StatefulSet", "postgres")}
    check(users == expected, f"k8s: {OWNER_SECRET} is used by {sorted(users)}, expected {sorted(expected)}")
    check(f"Username={APP_ACCOUNT};" in documents["Secret", "ticketflow-secrets"], "k8s: the apps don't use the limited account")
    check("App__PublicWebUrl" in documents["ConfigMap", "ticketflow-config"], "k8s: links in e-mails would lead to localhost")
    check("ticketflow-api-secrets" not in documents["Deployment", "worker"], "k8s: the worker gets the signing keys")


# ---------- docker compose ----------

def check_compose():
    services = json.loads(run("docker", "compose", "--env-file", os.devnull, "config", "--format", "json"))["services"]
    for name in ("api", "worker"):
        connection = services[name]["environment"]["ConnectionStrings__Postgres"]
        check(f"Username={APP_ACCOUNT};" in connection, f"compose: {name} doesn't use the limited account")
    check("Jwt__SigningKey" not in services["worker"]["environment"], "compose: the worker gets the JWT key")
    for name, service in services.items():
        for port in service.get("ports", []):
            check(name == "web" or port.get("host_ip") == "127.0.0.1", f"compose: {name} is open to the network on {port['published']}")


check_azure()
check_kubernetes()
check_compose()
if problems:
    sys.exit("\n".join(problems))
print("Deployment files are fine.")
