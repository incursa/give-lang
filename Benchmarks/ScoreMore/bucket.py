"""Omit the optional reflection-only serialized plan round trip in both score hosts."""
from pathlib import Path

root = Path(__file__).resolve().parents[2]
original = (root / "Benchmarks/Fclones/Bucket.cs").read_text()
line = 'return VerifyTrace ? MapPlan.Read(Encoding.UTF8.GetBytes(plan.Write())) : plan;'
if original.count(line) != 1:
    raise ValueError("Fclones trace branch changed")
(root / "tmp/more/Bucket.cs").write_text(original.replace(line, "return plan;"))
