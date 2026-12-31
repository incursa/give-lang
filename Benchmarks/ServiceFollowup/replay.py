"""Offline verifier for the published exploratory baseline. Never launches a benchmark."""
from pathlib import Path

import capture as c

HERE = Path(__file__).resolve().parent
BUNDLE = HERE / "evidence/b100aeb.json.gz"
BASELINE = "b100aebbecf4087dd3efb3c330590678d808e6d5"
SHA = "a1985f155b075cd799a35d515d3da016e353e1b28ef27094b9bb92ccf8bb81a9"


def main():
    raw = c.report.read_bundle(BUNDLE, SHA)
    pins = raw["pins"]
    c.require(pins["source"]["revision"] == BASELINE, "revision")
    for file, digest in pins["followup"].items():
        c.require(c.run.digest(HERE / file) == digest, "changed baseline harness " + file)
    inspection = HERE / "evidence/b100aeb.inspect.json"
    c.require(c.run.digest(inspection) == pins["inspection"], "route artifact")
    route, = c.run.load(inspection)["exports"]
    c.require(route["name"] == "Quote" and route["cil"] == pins["route"], "route")
    print(route["cil"]["strategy"], route["cil"]["reason"])
    summary = c.present(raw)
    c.require((summary["checked_launches"], summary["timed_launches"]) == (36, 16), "launch count")
    for prior in c.results.archived():
        c.match(pins, prior)
        _, _, delta = c.results.compare(prior, raw)
        print("Historical reference", prior["pins"]["source"]["revision"])
        for row in delta["rows"]:
            print(row["case"], row["deployment"], "arm change %",
                  {k: round((v-1)*100, 1) for k, v in row["after_over_before"].items()})


if __name__ == "__main__":
    main()
