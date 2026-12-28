"""Resolve release component dependencies, give the library install order, and check the qualified library pins.

scripts/release-components.json lists the release label, the component versions, their libraries and prerequisites.
scripts/release-pins.json pins the SHA-256 of every qualified dist/native EFXJ per lane, with its library references.
"""
from pathlib import Path
import hashlib
import json

# Must equal public-policy.json sampleCompany/sampleOwner.
SAMPLE_COMPANY = 'FERRYDEMO'
SAMPLE_OWNER = 'FERRYOWNER'


def digest(data):
    return hashlib.sha256(data).hexdigest()


def read_json(path):
    return json.loads(Path(path).read_bytes())


def resolve(config, selected):
    """Return prerequisites before dependents. Reject missing nodes and cycles."""
    ordered, visiting = [], set()
    def visit(name):
        if name in visiting:
            raise ValueError("Dependency cycle: " + name)
        if name in ordered:
            return
        if name in config['external']:
            ordered.append(name)
            return
        if name not in config['components']:
            raise ValueError("Unknown component: " + name)
        visiting.add(name)
        for dependency in config['components'][name]['requires']:
            visit(dependency)
        visiting.remove(name)
        ordered.append(name)
    for name in selected:
        visit(name)
    return ordered


def library_version(config, library):
    """The version of the component that holds a library."""
    for component in config['components'].values():
        if library in component['libraries']:
            return component['version']
    raise ValueError("Library is in no component: " + library)


def library_description(config, library, name):
    """The library Description Epicor shows: "Ferry <component version>: <name>"."""
    return "Ferry " + library_version(config, library) + ": " + name


def validate_graph(config, lane):
    """Check declared dependencies against every native library reference."""
    owners = {}
    for name, component in config['components'].items():
        for library in component['libraries']:
            if library in owners:
                raise ValueError("Duplicate library: " + library)
            owners[library] = name
    if set(owners) != set(lane['libraries']):
        raise ValueError("Component membership differs from the pinned libraries.")
    external = {lib: name for name, entry in config['external'].items() for lib in entry['libraries']}
    for library, record in lane['libraries'].items():
        available = resolve(config, [owners[library]])
        for reference in record['references']:
            dependency = owners.get(reference, external.get(reference))
            if dependency not in available:
                raise ValueError(library + " lacks dependency " + reference)


def ordered_libraries(config, lane, components):
    """Libraries of the selected components, each after the libraries it references (an import order)."""
    selected = {lib for name in components for lib in config['components'][name]['libraries']}
    result, visiting = [], set()
    def visit(library):
        if library in result:
            return
        if library in visiting:
            raise ValueError("Native library dependency cycle: " + library)
        visiting.add(library)
        for dependency in lane['libraries'][library]['references']:
            if dependency in selected:
                visit(dependency)
        visiting.remove(library)
        result.append(library)
    for name in components:
        for library in config['components'][name]['libraries']:
            visit(library)
    return result


def check_source(root, lane, config):
    """Reject a dist/native EFXJ that differs from its qualified pin, lacks its version prefix, or carries real identities."""
    for library, record in lane['libraries'].items():
        path = root / 'dist/native' / lane['lane'] / (library + '.efxj')
        if digest(path.read_bytes()) != record['sha256']:
            raise ValueError("Requalify changed native source: " + library)
        value = read_json(path)['Library']
        if not value['Description'].startswith("Ferry " + library_version(config, library) + ": "):
            raise ValueError("Library description lacks its version prefix: " + library)
        if value['Owner'] != SAMPLE_OWNER or value['OwnedByCompany'] != SAMPLE_COMPANY:
            raise ValueError("Distribution requires fake installation identities.")
        if value['LibraryMappings'] != [{'Company': SAMPLE_COMPANY, 'Allowed': True}]:
            raise ValueError("Distribution requires a fake company mapping.")
