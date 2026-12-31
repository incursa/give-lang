"""Small executable substitution rule for behavioral shapes. No compiler dependencies."""
from dataclasses import dataclass


@dataclass(frozen=True, eq=False)
class Identity:
    """A host-owned witness. Labels are for humans and confer no identity."""
    label: str


@dataclass(frozen=True)
class Method:
    name: str
    inputs: tuple[str, ...]
    output: str
    effect: str                       # pure | read | ordered
    demand: str                       # deferred | ordered
    receiver: str | None = None
    groups: tuple[str, ...] = ()
    access: str = "none"              # none | invocation | shared | exclusive
    promises: frozenset[str] = frozenset()

    def validate(self):
        if not self.name or not self.output or not all(self.inputs):
            raise ValueError("Incomplete signature")
        if self.effect not in ("pure", "read", "ordered"):
            raise ValueError(f"{self.name}: unknown effect")
        if self.promises - {"scoped", "cancelSafe", "wholeUpdate", "ordinal"}:
            raise ValueError(f"{self.name}: unknown promise")
        if "wholeUpdate" in self.promises and self.access != "exclusive":
            raise ValueError(f"{self.name}: whole update needs exclusion")
        if self.access == "none":
            if self.effect == "ordered" or self.receiver is not None or self.groups:
                raise ValueError(f"{self.name}: inconsistent access")
        else:
            if self.effect == "pure" or not self.receiver or self.access not in ("invocation", "shared", "exclusive"):
                raise ValueError(f"{self.name}: missing receiver or admission policy")
            if self.access == "invocation" and self.effect != "ordered":
                raise ValueError(f"{self.name}: invocation order requires an ordered call")
            if (self.access == "invocation") != (not self.groups):
                raise ValueError(f"{self.name}: inconsistent access groups")
        if len(self.groups) > 16 or len(self.groups) != len(set(self.groups)):
            raise ValueError(f"{self.name}: invalid group count or duplicates")
        if any(not (g.isascii() and g.isidentifier() and len(g) <= 200) for g in self.groups):
            raise ValueError(f"{self.name}: invalid group name")
        if self.demand not in ("deferred", "ordered", "eager"):
            raise ValueError(f"{self.name}: unknown demand")


@dataclass(frozen=True)
class Requirement:
    methods: tuple[Method, ...]
    interface: Identity | None = None  # None means structural
    session: bool = False             # exclusive ownership for the entire conversation


@dataclass(frozen=True)
class Binding:
    method: Method
    scope: Identity | None = None
    cleanup: str = "unknown"
    failure: str = "unknown"


@dataclass(frozen=True)
class Value:
    bindings: tuple[Binding, ...]
    interfaces: tuple[Identity, ...] = ()
    session: bool = False


@dataclass(frozen=True)
class Issue:
    member: str
    code: str
    expected: object
    actual: object


def conflict(left: Binding, right: Binding) -> bool:
    """Predicted conflict between two calls from distinct invocations, after checking."""
    if left.scope is None or left.scope is not right.scope:
        return False
    a, b = left.method, right.method
    return "exclusive" in (a.access, b.access) and not set(a.groups).isdisjoint(b.groups)


def check(requirement: Requirement, value: Value) -> list[Issue]:
    """Exact visible effects and access, joined cleanup, propagated failures.

    A shared receiver may be renamed at the binding boundary. Its aliases must
    still agree by identity across the entire requested view, in both directions.
    """
    issues = []

    def compare(name, field, expected, actual):
        if expected != actual:
            issues.append(Issue(name, field, expected, actual))

    if requirement.interface is not None:
        if not isinstance(requirement.interface, Identity):
            raise ValueError("Interface requires a nominal identity")
        if not any(requirement.interface is brand for brand in value.interfaces):
            issues.append(Issue("*", "interface", requirement.interface.label, "missing declaration"))
    if requirement.session:
        compare("*", "session", True, value.session is True)
    offered = {}
    for binding in value.bindings:
        m = binding.method
        m.validate()
        if m.name in offered:
            raise ValueError(f"Ambiguous provider member {m.name}")
        offered[m.name] = binding

    seen, receivers, symbols, scopes = set(), {}, {}, {}
    for expected in requirement.methods:
        expected.validate()
        name = expected.name
        if name in seen or expected.demand != ("ordered" if expected.effect == "ordered" else "deferred"):
            raise ValueError(f"Ambiguous or inconsistent requirement {name}")
        seen.add(name)
        binding = offered.get(name)
        if binding is None:
            issues.append(Issue(name, "member", "present", "absent"))
            continue
        actual = binding.method
        for field in ("inputs", "output", "effect", "demand", "access"):
            compare(name, field, getattr(expected, field), getattr(actual, field))
        compare(name, "groups", sorted(expected.groups), sorted(actual.groups))
        if not expected.promises <= actual.promises:
            issues.append(Issue(name, "promises", sorted(expected.promises), sorted(actual.promises)))
        compare(name, "cleanup", "joined", binding.cleanup)
        compare(name, "failure", "propagate", binding.failure)
        if expected.receiver:
            scope = binding.scope
            if not isinstance(scope, Identity):
                issues.append(Issue(name, "identity", "scope witness", "missing"))
                continue
            receiver = expected.receiver
            if receivers.setdefault(receiver, (actual.receiver, scope)) != (actual.receiver, scope):
                issues.append(Issue(name, "split", receiver, "different symbol or scope"))
            compare(name, "symbol", receiver, symbols.setdefault(actual.receiver, receiver))
            compare(name, "alias", receiver, scopes.setdefault(scope, receiver))
    return issues


def from_export(api, export: str) -> tuple[Method, ...]:
    """Decode only what public CIL library metadata can establish."""
    if api["schema"] not in ("monadsharp.library.v1", "monadsharp.library.v2"):
        raise ValueError("Unknown library schema")
    selected, = (item for item in api["exports"] if item["name"] == export)
    methods = []
    for declaration in selected["clrImports"]:
        effect = declaration["effect"]
        groups = tuple(declaration.get("groups", ()))
        if "groups" in declaration and (not groups or api["schema"] != "monadsharp.library.v2"):
            raise ValueError("Invalid grouped declaration")
        method = Method(declaration["name"],
                        tuple(declaration[k] for k in ("input", "secondInput") if k in declaration),
                        declaration["output"], effect,
                        "ordered" if effect == "ordered" else "deferred",
                        declaration.get("resource"), groups,
                        "exclusive" if groups else "invocation" if effect == "ordered" else "none")
        method.validate()
        methods.append(method)
    return tuple(methods)
