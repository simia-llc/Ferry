"""Package the separately installed FerryClient/Get browser-client endpoint."""
import argparse
import base64
import hashlib
import json
import uuid
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / 'scripts'))
import release_components  # noqa: E402


def build_client_library(source, descriptor, version, company, owner):
    data = source.read_bytes()
    meta = json.loads(descriptor.read_text(encoding='utf-8'))
    if meta['contract'] != 'ferry/browser-client/1' or meta['sha256'] != hashlib.sha256(data).hexdigest() or meta['bytes'] != len(data):
        raise ValueError('Browser client descriptor does not match source')
    encoded = base64.b64encode(data).decode('ascii')
    description = base64.b64encode(json.dumps(meta, separators=(',', ':')).encode()).decode('ascii')
    body = {'Code': f'oDescriptor = System.Text.Encoding.UTF8.GetString(System.Convert.FromBase64String("{description}"));\n'
                    f'oSource = System.Text.Encoding.UTF8.GetString(System.Convert.FromBase64String("{encoded}"));',
            'Usings': ''}
    signature = [{'Response': True, 'ParameterID': i, 'ArgumentName': name, 'Order': i, 'DataType': 'System.String',
                  'Optional': False, 'Description': ''}
                 for i, name in enumerate(['oDescriptor', 'oSource'], 1)]
    functions = [{'FunctionID': 'Get', 'Description': 'Read the installed client descriptor and source', 'Kind': 2,
                  'RequireTransaction': False, 'SingleRowMode': False, 'Private': False, 'Disabled': False, 'Invalid': False,
                  'Thumbnail': None, 'FunctionSignature': signature, 'Body': json.dumps(body, separators=(',', ':'))}]
    if 'declarations' in meta:
        declarations = source.with_name('ferry-browser-client.d.ts').read_bytes()
        types_meta = meta['declarations']
        if (types_meta['bytes'] != len(declarations) or types_meta['sha256'] != hashlib.sha256(declarations).hexdigest()
                or types_meta['sourceSha256'] != meta['sha256']):
            raise ValueError('Browser declarations do not match runtime descriptor')
        encoded_types = base64.b64encode(declarations).decode('ascii')
        encoded_meta = base64.b64encode(json.dumps(types_meta, separators=(',', ':')).encode()).decode('ascii')
        types_body = {'Code': f'oDescriptor = System.Text.Encoding.UTF8.GetString(System.Convert.FromBase64String("{encoded_meta}"));\n'
                              f'oDeclarations = System.Text.Encoding.UTF8.GetString(System.Convert.FromBase64String("{encoded_types}"));',
                      'Usings': ''}
        types_signature = [dict(row, ArgumentName='oDeclarations' if row['ArgumentName'] == 'oSource' else row['ArgumentName'])
                           for row in signature]
        functions.append({'FunctionID': 'GetTypes', 'Description': 'Read declarations bound to the installed client source', 'Kind': 2,
                          'RequireTransaction': False, 'SingleRowMode': False, 'Private': False, 'Disabled': False, 'Invalid': False,
                          'Thumbnail': None, 'FunctionSignature': types_signature, 'Body': json.dumps(types_body, separators=(',', ':'))})
    return {'Mode': 'Backup', 'Version': version, 'SystemCode': 'ERP', 'LibraryId': 'FerryClient', 'Library': {
        'OriginalID': 'FerryClient', 'Description': release_components.library_description(
            release_components.read_json(ROOT / 'scripts/release-components.json'), 'FerryClient', 'browser client'),
        'GlobalID': str(uuid.uuid5(uuid.NAMESPACE_DNS, 'ferry-FerryClient')),
        'EpicorVersion': version, 'Revision': 1, 'Published': True, 'Private': False, 'Disabled': False, 'Mode': 0,
        'AllowCustomCodeWidgets': False, 'AllowCustomCodeFunctions': True, 'DirectDBAccess': 0,
        'OwnedByCompany': company, 'Owner': owner, 'SharedWithGroup': '', 'LibraryReferences': [],
        'LibraryMappings': [{'Company': company, 'Allowed': True}],
        'Functions': functions}}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--client-dir', type=Path, required=True)
    parser.add_argument('--epicor-version', required=True)
    parser.add_argument('--company', required=True)
    parser.add_argument('--owner', required=True)
    parser.add_argument('--out-dir', type=Path, required=True)
    args = parser.parse_args()
    package = build_client_library(args.client_dir/'ferry-browser-client.js', args.client_dir/'ferry-browser-client.json',
                                   args.epicor_version, args.company, args.owner)
    args.out_dir.mkdir(parents=True, exist_ok=True)
    path = args.out_dir/'FerryClient.efxj'
    with path.open('x', encoding='utf-8-sig') as f:
        json.dump(package, f, ensure_ascii=False, separators=(',', ':'))
    print(json.dumps({'path': str(path), 'sha256': hashlib.sha256(path.read_bytes()).hexdigest(), 'nativeQualification': False}))
