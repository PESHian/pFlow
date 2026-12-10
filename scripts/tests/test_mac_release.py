import hashlib
import importlib.util
import json
from pathlib import Path
import plistlib
import shutil
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('mac_release', SCRIPTS / 'mac_release.py')
release = importlib.util.module_from_spec(spec); spec.loader.exec_module(release)
TEAM = 'PFLOWTEST1'
IDENTITY = 'A' * 40
ENV = dict(PFLOW_DEVELOPER_TEAM=TEAM, PFLOW_SIGNING_IDENTITY=IDENTITY, PFLOW_APPROVED_PUBLISHER='Fictional Publisher')


class MacReleaseTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.app = self.root / 'built.app'
        (self.app / 'Contents/MacOS').mkdir(parents=True)
        (self.app / 'Contents/Helpers').mkdir()
        for name in ['MacOS/pFlow', 'Helpers/whisper-cli']:
            (self.app / 'Contents' / name).write_bytes(bytes.fromhex('cffaedfe') + b'fictional')
        info = dict(CFBundleIdentifier='com.pesh.pflow', CFBundleExecutable='pFlow', CFBundleShortVersionString='0.3.6', PFLOWUpdateTeamID=TEAM)
        (self.app / 'Contents/Info.plist').write_bytes(plistlib.dumps(info))
        key = self.root / 'fixture.p8'; key.write_text('fictional key')
        self.env = dict(ENV, PFLOW_NOTARY_KEY=str(key), PFLOW_NOTARY_KEY_ID='ABC123DE45',
                        PFLOW_NOTARY_ISSUER='12345678-1234-1234-1234-123456789012')
        self.dist = self.root / 'dist'
        self.calls = []
        self.status = 'Accepted'
        self.toolFails = lambda args: False
        self.details = b'flags=0x10000(runtime)\nTimestamp=Oct 19, 2026\n'
        self.entitlements = {}
        self.gatekeeper = b'assessments enabled\n'
        self.stage = None
        self.addCleanup(patch.stopall)
        patch.object(release, 'run', side_effect=self.command).start()
        patch.object(release.subprocess, 'run', side_effect=lambda *a, **kw: SimpleNamespace(returncode=0, stderr=self.details)).start()

    def command(self, *values):
        args = tuple(map(str, values)); self.calls.append(args)
        if self.toolFails(args):
            raise RuntimeError('Controlled tool failure')
        if args[:2] == ('security', 'find-identity'):
            return (f'1) {"B"*40} "Developer ID Application: Another Publisher (OTHERTEAM1)"\n'
                    f'2) {IDENTITY} "Developer ID Application: Fictional Publisher ({TEAM})"\n').encode()
        if args[:3] == ('git', 'rev-parse', 'HEAD'):
            return b'c' * 40
        if args == ('spctl', '--status'):
            return self.gatekeeper
        if args[:3] == ('codesign', '--display', '--entitlements'):
            self.assertIn('--xml', args)
            return plistlib.dumps(self.entitlements)
        if args[0] == 'ditto' and '-c' not in args:
            shutil.copytree(args[1], args[2]); self.stage = Path(args[2]).parent
        if args[:3] == ('xcrun', 'notarytool', 'submit'):
            return json.dumps(dict(status=self.status, id='12345678-1234-1234-1234-123456789012')).encode()
        if args[:3] == ('xcrun', 'stapler', 'staple'):
            path = Path(args[3])
            if path.suffix == '.dmg': path.write_bytes(path.read_bytes() + b'-ticket')
            else: (path / 'ticket').write_bytes(b'fictional ticket')
        if args[:2] == ('hdiutil', 'create'):
            if any(a[:3] == ('xcrun', 'notarytool', 'submit') for a in self.calls):
                self.assertTrue((self.stage / 'pFlow by Pesh.app/ticket').exists())
            Path(args[-1]).write_bytes(b'fictional-dmg')
        if args[0] == 'codesign' and '--force' in args and args[-1].endswith('.dmg'):
            path = Path(args[-1]); path.write_bytes(path.read_bytes() + b'-signature')
        if args[:2] == ('hdiutil', 'attach'):
            mount = Path(args[args.index('-mountpoint')+1])
            shutil.copytree(self.stage / 'pFlow by Pesh.app', mount / 'pFlow by Pesh.app')
        return b''

    def package(self, **kwargs):
        return release.package(self.app, self.dist, env=self.env, **kwargs)

    def test_release_rejects_the_debug_self_test_entry(self):
        with tempfile.TemporaryDirectory() as folder:
            app = Path(folder) / 'pFlow.app'
            macos = app / 'Contents/MacOS'; macos.mkdir(parents=True)
            (macos / 'pFlow').write_bytes(b'\x00code\x00--apply-update\x00')
            release.require_no_debug_entry(app)
            (macos / 'pFlow.debug.dylib').write_bytes(b'\x00code\x00--pflow-inline-selftest\x00')
            with self.assertRaises(ValueError):
                release.require_no_debug_entry(app)

    def test_release_rejects_a_home_folder_path_in_any_bundle_file(self):
        release.require_no_owner_paths(self.app)
        nested = self.app / 'Contents/Resources/en.lproj'; nested.mkdir(parents=True)
        (nested / 'notes.strings').write_bytes(b'built at /Users/ but no account, /home/runner/work')
        release.require_no_owner_paths(self.app)
        (self.app / 'Contents/Helpers/whisper-cli').write_bytes(bytes.fromhex('cffaedfe') + b'\x00/Users/fictional-builder/src/whisper.cpp\x00')
        with self.assertRaisesRegex(ValueError, 'Contents/Helpers/whisper-cli'):
            self.package(testing=True)
        self.assertFalse((self.dist / 'pFlow-Mac-0.3.6-testing.dmg').exists())
        self.assertFalse(any(a[:2] == ('hdiutil', 'create') for a in self.calls))

    def test_testing_copy_signed_with_the_local_key_inside_out(self):
        local = 'D' * 40
        release.package(self.app, self.dist, testing=True, env=dict(PFLOW_LOCAL_IDENTITY=local, PFLOW_LOCAL_KEYCHAIN='/fictional/k.keychain-db'))
        signs = [a for a in self.calls if a[:2] == ('codesign', '--force')]
        self.assertTrue(signs and all(a[2:4] == ('--sign', local) and '--preserve-metadata=entitlements' in a for a in signs))
        self.assertTrue(all('--keychain' in a and '--timestamp' not in a for a in signs))
        signed = [Path(a[-1]).name for a in signs]
        self.assertEqual(signed[-1], 'pFlow by Pesh.app', 'the app bundle last, after everything inside it')
        self.assertIn('whisper-cli', signed)
        checks = [a for a in self.calls if a[:3] == ('codesign', '--verify', '--strict') and '-R' in a]
        self.assertEqual(len(checks), len(signs))
        self.assertTrue(all(a[a.index('-R') + 1] == f'=certificate leaf = H"{local.lower()}"' for a in checks))
        self.assertFalse((self.dist / 'pFlow-Mac-0.3.6-testing.dmg.trusted.json').exists())

    def test_testing_copy_without_a_local_key_stays_as_built(self):
        release.package(self.app, self.dist, testing=True, env={})
        self.assertFalse([a for a in self.calls if a[:2] == ('codesign', '--force')])

    def test_a_malformed_local_key_is_refused(self):
        with self.assertRaises(ValueError):
            release.package(self.app, self.dist, testing=True, env=dict(PFLOW_LOCAL_IDENTITY='Pesh'))

    def test_signs_inside_out_and_hashes_only_final_bytes(self):
        dmg = self.package()
        self.assertEqual(dmg.read_bytes(), b'fictional-dmg-signature-ticket')
        receipt = json.loads(dmg.with_name(dmg.name + '.trusted.json').read_text())
        self.assertEqual(receipt['sha256'], hashlib.sha256(dmg.read_bytes()).hexdigest())
        self.assertEqual(receipt['bytes'], dmg.stat().st_size)
        self.assertEqual(receipt['teamID'], TEAM)
        signed = [a for a in self.calls if a[0] == 'codesign' and '--force' in a]
        self.assertTrue(signed[0][-1].endswith('whisper-cli'))
        self.assertTrue(signed[-2][-1].endswith('.app'))
        self.assertTrue(all(IDENTITY in a for a in signed))
        self.assertEqual(sum(a[:3] == ('xcrun', 'notarytool', 'submit') for a in self.calls), 2)

    def test_api_key_auth_is_used_for_history_and_both_submissions(self):
        key = self.root / 'fictional.p8'; key.write_text('fictional private key')
        env = dict(ENV, PFLOW_NOTARY_KEY=str(key), PFLOW_NOTARY_KEY_ID='ABC123DE45',
                   PFLOW_NOTARY_ISSUER='12345678-1234-1234-1234-123456789012')
        release.package(self.app, self.dist, env=env)
        calls = [a for a in self.calls if a[:2] == ('xcrun', 'notarytool')]
        self.assertEqual(len(calls), 3)
        for call in calls:
            self.assertEqual(call[call.index('--key') + 1], str(key))
            self.assertEqual(call[call.index('--key-id') + 1], 'ABC123DE45')
            self.assertEqual(call[call.index('--issuer') + 1], env['PFLOW_NOTARY_ISSUER'])
            self.assertNotIn('--keychain-profile', call)
        self.assertEqual(sum(a[:3] == ('xcrun', 'stapler', 'validate') for a in self.calls), 3)

    def test_partial_or_invalid_api_auth_never_falls_back_to_profile(self):
        key = self.root / 'fictional.p8'; key.write_text('fictional private key')
        values = dict(PFLOW_NOTARY_KEY=str(key), PFLOW_NOTARY_KEY_ID='ABC123DE45',
                      PFLOW_NOTARY_ISSUER='12345678-1234-1234-1234-123456789012')
        for field in values:
            for bad in ['', 'invalid']:
                with self.subTest(field=field, bad=bad):
                    self.calls.clear()
                    with self.assertRaises(ValueError):
                        release.preflight(dict(ENV, **(values | {field: bad})))
                    self.assertFalse(any(a[:2] == ('xcrun', 'notarytool') for a in self.calls))

    def test_missing_api_auth_never_uses_a_keychain_profile(self):
        for profile in ['', 'fictional-profile']:
            self.calls.clear()
            with self.assertRaisesRegex(ValueError, 'all three'):
                release.preflight(dict(ENV, PFLOW_NOTARY_PROFILE=profile))
            self.assertFalse(any(a[:2] == ('xcrun', 'notarytool') for a in self.calls))

    def test_notary_exit_zero_without_accepted_is_rejected(self):
        for status in ['Invalid', 'In Progress', 'Rejected', '']:
            with self.subTest(status=status):
                self.status = status
                with self.assertRaises(ValueError): self.package()
                self.assertFalse(list(self.dist.glob('*.trusted.json')))

    def test_failed_trust_step_never_creates_receipt(self):
        for step in [('codesign', '--verify'), ('spctl', '--assess'), ('xcrun', 'stapler', 'validate')]:
            with self.subTest(step=step):
                self.toolFails = lambda args: args[:len(step)] == step
                with self.assertRaises(RuntimeError): self.package()
                self.assertFalse(list(self.dist.glob('*.trusted.json')))

    def test_dmg_assessment_failure_blocks_distribution(self):
        self.toolFails = lambda args: args[0] == 'spctl' and args[-1].endswith('.dmg')
        with self.assertRaises(RuntimeError): self.package()
        self.assertFalse(list(self.dist.glob('*.dmg')))

    def test_timestamp_and_runtime_are_required(self):
        for details in [b'flags=0x10000(runtime)\n', b'Timestamp=Oct 19, 2026\n']:
            self.details = details
            with self.assertRaises(ValueError): self.package()

    def test_debug_entitlement_is_rejected(self):
        self.entitlements = {'com.apple.security.get-task-allow': True}
        with self.assertRaises(ValueError): self.package()
        self.assertFalse(list(self.dist.glob('*.trusted.json')))

    def test_disabled_gatekeeper_cannot_authorize_receipt(self):
        self.gatekeeper = b'assessments disabled\n'
        with self.assertRaises(ValueError): self.package()
        self.assertFalse(any(a[:2] == ('xcrun', 'notarytool') for a in self.calls))

    def test_wrong_team_identity_or_unapproved_publisher_fails(self):
        for field, value in [('PFLOW_DEVELOPER_TEAM', 'OTHERTEAM1'), ('PFLOW_SIGNING_IDENTITY', 'B'*40), ('PFLOW_APPROVED_PUBLISHER', 'Someone Else')]:
            with self.subTest(field=field):
                with self.assertRaises(ValueError): release.package(self.app, self.dist, env=dict(ENV, **{field:value}))
        self.assertFalse(any(a[:2] == ('xcrun', 'notarytool') for a in self.calls))

    def test_only_the_pflow_executable_is_packaged(self):
        info = plistlib.loads((self.app / 'Contents/Info.plist').read_bytes())
        for name in ['PFlow', '../pFlow', 'Other']:
            with self.subTest(name=name):
                (self.app / 'Contents/Info.plist').write_bytes(plistlib.dumps(dict(info, CFBundleExecutable=name)))
                with self.assertRaises(ValueError): self.package(testing=True)
        (self.app / 'Contents/Info.plist').write_bytes(plistlib.dumps(info))
        executable = self.app / 'Contents/MacOS/pFlow'
        executable.unlink(); executable.symlink_to(self.app / 'Contents/Helpers/whisper-cli')
        with self.assertRaises(ValueError): self.package(testing=True)
        self.assertFalse(any(a[0] == 'lipo' for a in self.calls))
        self.assertFalse(list(self.dist.glob('*.dmg')))

    def requirements_set_by(self, calls):
        found = []
        for args in calls:
            if args[0] != 'codesign': continue
            for index, arg in enumerate(args):
                if arg in ('--requirements', '-r') and index + 1 < len(args):
                    found.append(args[index + 1])
                elif arg.startswith('--requirements=') or arg.startswith('-r='):
                    found.append(arg.split('=', 1)[1])
        return found

    def test_no_build_path_signs_with_a_requirement_lacking_a_certificate_anchor(self):
        # A designated requirement without an anchor (for example identifier-only) would
        # let any local app signed with the same identifier inherit pFlow's privacy grants.
        self.package(testing=True)
        testing = list(self.calls); self.calls.clear()
        self.package()
        for name, calls in (('testing', testing), ('production', self.calls)):
            with self.subTest(path=name):
                signing = [a for a in calls if a[0] == 'codesign' and '--sign' in a]
                if name == 'testing': self.assertEqual(len(signing), 0, 'testing keeps the build signature as is')
                else: self.assertGreaterEqual(len(signing), 3)
                for requirement in self.requirements_set_by(calls):
                    self.assertIn('anchor', requirement, f'{name}: {requirement}')
                self.assertTrue(any(a[:4] == ('codesign', '--verify', '--deep', '--strict') for a in calls))

    def test_no_build_file_writes_a_designated_requirement_without_an_anchor(self):
        root = SCRIPTS.parent
        files = [*root.glob('scripts/**/*.py'), *root.glob('scripts/**/*.sh'), *root.glob('*.sh'), root / 'project.yml',
                 *root.glob('**/*.xcconfig'), *root.glob('**/Package.swift'), *root.glob('.github/workflows/*.yml')]
        files = [f for f in files if not {'windows', 'build', '.build', 'tests'} & set(f.parts)]
        scanned = []
        for path in files:
            if not path.is_file(): continue
            scanned.append(path.name)
            for number, line in enumerate(path.read_text().splitlines(), 1):
                if 'designated =>' in line or 'OTHER_CODE_SIGN_FLAGS' in line or '--requirements' in line:
                    self.assertIn('anchor', line, f'{path.relative_to(root)}:{number}: {line.strip()}')
        self.assertIn('mac_release.py', scanned); self.assertIn('project.yml', scanned)

    def test_testing_removes_stale_receipt_and_never_notarizes(self):
        self.dist.mkdir()
        (self.dist / 'pFlow-Mac-0.3.6-testing.dmg.trusted.json').write_text('stale')
        self.package(testing=True)
        self.assertFalse(list(self.dist.glob('*.trusted.json')))
        self.assertFalse(any(a[0] == 'security' or a[:2] == ('xcrun', 'notarytool') for a in self.calls))


if __name__ == '__main__': unittest.main()
