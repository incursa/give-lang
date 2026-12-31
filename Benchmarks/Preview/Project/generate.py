"""Generate a reproducible 100,000-line print tariff package for CLI and editor checks."""
from pathlib import Path
import hashlib
import sys

REGIONS = 25
BANDS = 24
SERVICES = ("Pickup", "Local", "Mail", "Express")


def schedule(region):
    lines = [
        f"namespace Tariffs.Zone{region:02};",
        "",
        "// Prices in cents. Each additional block of twenty sheets earns a handling charge.",
        "public record Batch {",
        "    int sheets;",
        "    requires Printable;",
        "",
        "    operation int Quote() {",
        "        return BaseCost(self.sheets) + Charges(self.sheets);",
        "    }",
        "}",
        "",
        "private bool Printable(int sheets) {",
        "    return sheets > 0 && sheets <= 10000;",
        "}",
        "",
        "private int BaseCost(int sheets) {",
        "    return sheets * 3;",
        "}",
        "",
        "private int Charges(int sheets) {",
    ]
    for band in range(BANDS):
        start = "    return " if band == 0 else "         + "
        lines.append(start + f"Band{band:02}(sheets)" + (";" if band == BANDS - 1 else ""))
    lines.append("}")
    for band in range(BANDS):
        lines.extend(["", f"private int Band{band:02}(int sheets) {{"])
        for step in range(20):
            index = 20 * band + step + 1
            fee = 1 + (region * 37 + index * 17) % 5
            lines.extend([f"    var fee{step:02} = if (", f"        sheets < {index * 20}", "    ) {",
                          "        0", "    } else {", f"        {fee}", "    };"])
        for step in range(20):
            start = "    return " if step == 0 else "         + "
            lines.append(start + f"fee{step:02}" + (";" if step == 19 else ""))
        lines.append("}")
    return lines


def entries(region):
    lines = [f"namespace Shops.Zone{region:02};", f"import Tariffs.Zone{region:02};"]
    for index, name in enumerate(SERVICES):
        lines.extend(["", f"public int {name}(int sheets) {{", "    var order = Batch(sheets);",
                      "    var shipping = if (sheets < 500) {", f"        {index * 150}",
                      "    } else {", f"        {index * 200}", "    };",
                      "    return order.Quote() + shipping;", "}"])
    return lines


def generate(folder):
    folder.mkdir(parents=True)
    digest = hashlib.sha256()
    for region in range(REGIONS):
        charges, shops = schedule(region), entries(region)
        if len(charges) + len(shops) != 4000:
            raise ValueError((len(charges), len(shops)))
        for kind, lines in (("Tariff", charges), ("Shop", shops)):
            data = ("\n".join(lines) + "\n").encode()
            (folder / f"{kind}{region:02}.gv").write_bytes(data)
            digest.update(data)
    return digest.hexdigest()


if __name__ == "__main__":
    print(generate(Path(sys.argv[1])))
