#!/usr/bin/env python3
"""Fail a build on high-severity CodeQL findings, and report the rest.

Exists because this repository is private, where publishing to GitHub's Security
tab requires Advanced Security - a paid product. The analysis still runs in full;
only the publish step is unavailable. So the findings are gated here instead of
being read there.

Severity-gated rather than all-or-nothing. The security-and-quality suite reports
maintainability observations alongside vulnerabilities, and a job that failed on
every one of those would be switched off within a week. The threshold matches the
dependency audit's: high and critical fail, everything else is reported and left
for a human to judge.

Usage: gate-sarif.py <file.sarif> [...]
"""

import json
import sys

# CodeQL scores security findings on CVSS, where 7.0 is the floor for "high".
HIGH = 7.0


def severity_of(rule):
    try:
        return float(rule.get("properties", {}).get("security-severity", 0))
    except (TypeError, ValueError):
        # A rule with no security severity is a quality rule, not a silent zero
        # risk - it simply is not the kind of finding this gate is about.
        return 0.0


def main(paths):
    if not paths:
        print("::error::No SARIF files were given; the analysis did not run.")
        return 1

    high = []
    other = 0

    for path in paths:
        with open(path, encoding="utf-8") as handle:
            sarif = json.load(handle)

        for run in sarif.get("runs", []):
            driver = run.get("tool", {}).get("driver", {})
            rules = {rule["id"]: rule for rule in driver.get("rules", []) if "id" in rule}

            for result in run.get("results", []):
                rule = rules.get(result.get("ruleId"), {})
                message = result.get("message", {}).get("text", "").replace("\n", " ")

                location = ""
                for physical in result.get("locations", []):
                    artifact = physical.get("physicalLocation", {}).get("artifactLocation", {})
                    line = physical.get("physicalLocation", {}).get("region", {}).get("startLine")
                    if artifact.get("uri"):
                        location = f'{artifact["uri"]}:{line or "?"}'
                    break

                if severity_of(rule) >= HIGH:
                    high.append((result.get("ruleId"), severity_of(rule), location, message))
                else:
                    other += 1

    print(f"High or critical security findings: {len(high)}")
    print(f"Other findings (quality, low, medium): {other}")

    for rule_id, severity, location, message in high:
        print(f"::error file={location}::{rule_id} ({severity}): {message}")

    return 1 if high else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
