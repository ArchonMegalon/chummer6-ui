#!/usr/bin/env python3
"""Build UI from a clean clone and a same-run cryptographically inventoried feed."""

from __future__ import annotations

import argparse
import base64
import copy
import ctypes
import errno
import hashlib
import io
import importlib.util
import json
import os
import re
import shutil
import stat
import subprocess
import sys
import tarfile
import tempfile
import urllib.request
import xml.etree.ElementTree as ET
from datetime import UTC, datetime
from pathlib import Path, PurePosixPath
from typing import Any
from zipfile import BadZipFile, ZIP_STORED, ZipFile, ZipInfo


CONTRACT = "chummer6-ui.fresh-package-plane-lock"
LEGACY_UNSEALED_CONTRACT_VERSION = 10
RECEIPT_CONTRACT = "chummer6-ui.fresh-package-plane-verification"
RETAINED_WINDOWS_BUNDLE_CONTRACT = (
    "chummer6-ui.retained-windows-publish-closure"
)
CURRENT_FEED_RECEIPT_CONTRACT = (
    "chummer6-ui.current-owner-contract-feed-verification"
)
OWNER_PACKAGE_CACHE_CONTRACT = "chummer6-ui.owner-package-artifact-cache/v1"
UI_OWNER_FEED_INVENTORY_CONTRACT = "chummer6-ui.owner-package-inventory/v1"
UI_OWNER_FEED_RECEIPT_CONTRACT = "chummer6-ui.owner-package-production/v1"
UI_OWNER_PRODUCER_LOCK_CONTRACT = "chummer6-ui.owner-package-plane-lock/v1"
UI_OWNER_PRODUCER_LOCK_PATH = "config/ui-owner-package-plane.lock.json"
SEALED_NEXT_AUTHORITY_ORACLE_PATH = "config/ui-next-authority-oracle-v10.json"
SEALED_NEXT_AUTHORITY_RECEIPT_CONTRACT = (
    "chummer6-ui.sealed-next-authority-cache-production/v1"
)
SEALED_NEXT_AUTHORITY_ORACLE = {'canonicalLock': {'blob': '49a83abae584bb0469fef445c26ff51d3a536948',
                   'commit': '6dd2a24ea58d838a56356db4f6ef1bd693ba477d',
                   'path': 'config/package-plane.lock.json',
                   'fixturePath': 'config/ui-next-authority-oracle-v10.json',
                   'rawSha256': '6dd5fa1413bfdcc5e74b1994426c240e8de1d722c299c47a5de2f9bef53ad5d3',
                   'rawSizeBytes': 85622,
                   'semanticCanonicalSha256': '6dd5fa1413bfdcc5e74b1994426c240e8de1d722c299c47a5de2f9bef53ad5d3',
                   'semanticCanonicalSizeBytes': 85622,
                   'tree': 'f8a1cc81e5fa3d36a3922ed7ef9a8012db6b7536'},
 'producerLock': {'absentAtCommit': True,
                  'path': 'config/ui-owner-package-plane.lock.json'}}
SPLIT_PRESEAL_VERIFIER_PATH = Path(__file__).with_name(
    "verify_split_preseal_publication.py"
)
UI_OWNER_CORE_PROPERTIES_RE = re.compile(
    r"^package/services/metadata/core-properties/[0-9a-f]{32}\.psmdcp$"
)
UI_OWNER_RELATIONSHIPS_NAMESPACE = (
    "http://schemas.openxmlformats.org/package/2006/relationships"
)
UI_OWNER_MANIFEST_RELATIONSHIP = (
    "http://schemas.microsoft.com/packaging/2010/07/manifest"
)
UI_OWNER_CORE_PROPERTIES_RELATIONSHIP = (
    "http://schemas.openxmlformats.org/package/2006/relationships/metadata/"
    "core-properties"
)
UI_OWNER_CANONICAL_ZIP_TIMESTAMP = (1980, 1, 1, 0, 0, 0)
UI_OWNER_CANONICAL_ZIP_EXTERNAL_ATTR = 0o100644 << 16
HUB_NO_SIBLINGS_RECEIPT_SHA256 = '77974681ae67cbfe39a3b9ed7b3b65e3d88790158b6b57a857322551c5ac0d66'
SHA256_RE = re.compile(r"^[0-9a-f]{64}$")
COMMIT_RE = re.compile(r"^[0-9a-f]{40}$")
PORTABLE_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$")
WINDOWS_RELEASE_CHANNEL = "preview"
WINDOWS_RELEASE_PLACEHOLDERS = frozenset(
    {"local", "local-rebuild", "run-local", "run-local-rebuild", "unpublished"}
)
EXPECTED_SDK_VERSION = "10.0.103"
EXPECTED_SDK_ARCHIVE = {
    "fileName": "dotnet-sdk-10.0.103-linux-x64.tar.gz",
    "rid": "linux-x64",
    "sha512": "bab94f13c57b2ac821d4924fe66084be9b44c41761ff7ff64522c8f7aba345659d31258401dcec31cc3cf6ccae1d012623075aca1c9b9165bcfe5ba9abda1c0c",
    "source": "https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.103/dotnet-sdk-10.0.103-linux-x64.tar.gz",
    "version": "10.0.103",
}
MAX_SDK_ARCHIVE_BYTES = 512 * 1024 * 1024
EXPECTED_OWNERS = {'chummer-core-engine': ('https://github.com/ArchonMegalon/chummer6-core.git',
                         '36404489a9caf473d18447ee0aee67bcf925b0cc'),
 'chummer-ui-kit': ('https://github.com/ArchonMegalon/chummer6-ui-kit.git',
                    '4dea0735ee47dca27f278c2566f6d44aac1c24bf')}
EXPECTED_PACKAGES = {
    "Chummer.Campaign.Contracts": ("chummer.run-services", "Chummer.Campaign.Contracts/Chummer.Campaign.Contracts.csproj", "Chummer.Campaign.Contracts.0.1.0-preview.nupkg", "0.1.0-preview"),
    "Chummer.Ui.Kit": ("chummer-ui-kit", "src/Chummer.Ui.Kit/Chummer.Ui.Kit.csproj", "Chummer.Ui.Kit.0.1.0-preview.nupkg", "0.1.0-preview"),
}
EXPECTED_UI_OWNER_SOURCES = {'Chummer.Campaign.Contracts': {'commit': 'c77395de9f733427ef952c851f4a95b063cb5573',
                                'ownerDirectory': 'chummer.run-services',
                                'project': 'Chummer.Campaign.Contracts/Chummer.Campaign.Contracts.csproj',
                                'projectSha256': '94c8d6582bc4b902673d5a09e6218adee82fdf7d5478a8b1e3434697b83957e0',
                                'repository': 'https://github.com/ArchonMegalon/chummer6-hub.git',
                                'sourceTree': '2ddd7c3bf307a4041ed68b754e93a6a26323743e'},
 'Chummer.Ui.Kit': {'commit': '4dea0735ee47dca27f278c2566f6d44aac1c24bf',
                    'ownerDirectory': 'chummer-ui-kit',
                    'project': 'src/Chummer.Ui.Kit/Chummer.Ui.Kit.csproj',
                    'projectSha256': '9386c6908b5495533729109c022e1cc00906a1285cd730bc35de3c7d5953c560',
                    'repository': 'https://github.com/ArchonMegalon/chummer6-ui-kit.git',
                    'sourceTree': '8922b6166e2a4df6c60a941cde941ac7ebf4eed1'}}
EXPECTED_HUB_CANONICAL_FEED = {'inventoryContract': 'chummer-hub.external-package-inventory/v4',
 'inventoryFileName': 'chummer-hub-packages.inventory.json',
 'inventorySha256': '1666a6546bbad85fe88c8cf6074c1b4f7f080a410d87e82ba2efe5a6eee1ea9a',
 'lockContract': 'chummer-hub.package-plane-lock/v5',
 'lockPath': 'eng/package-plane.lock.json',
 'lockSha256': 'e200570961fe6df49dcc375e289d406954ecd46435356d4f2ddcf027d6e4ae69',
 'packageVersion': '0.1.1-packageplane.20260927.1',
 'producerCommit': 'c77395de9f733427ef952c851f4a95b063cb5573',
 'producerDirectory': 'chummer.run-services',
 'producerPath': 'scripts/ai/bootstrap-hub-package-feed.py',
 'producerRepository': 'https://github.com/ArchonMegalon/chummer6-hub.git',
 'producerSha256': 'd53c2eb391082c8d0513ad0d4ce3bed2b07c373dcffc8505b4a670dc83849933',
 'receiptContract': 'chummer-hub.no-siblings-package-plane/v2',
 'receiptFileName': 'HUB_NO_SIBLINGS_PACKAGE_PLANE.generated.json',
 'receiptSha256': '77974681ae67cbfe39a3b9ed7b3b65e3d88790158b6b57a857322551c5ac0d66',
 'packages': [{'commit': 'af9a7e19c3bf331e96411dfb8f9e7820a98cab29',
               'fileName': 'Chummer.Hub.Registry.Contracts.0.1.1-packageplane.20260927.1.nupkg',
               'packageId': 'Chummer.Hub.Registry.Contracts',
               'project': 'Chummer.Hub.Registry.Contracts/Chummer.Hub.Registry.Contracts.csproj',
               'repository': 'https://github.com/ArchonMegalon/chummer6-hub-registry.git',
               'sha256': '354f68b2ef919934b5c809ea6e130dc90f3e761f5705cec2844587ef5844d3ce',
               'sizeBytes': 524814,
               'version': '0.1.1-packageplane.20260927.1'},
              {'commit': 'af9a7e19c3bf331e96411dfb8f9e7820a98cab29',
               'fileName': 'Chummer.Run.Registry.0.1.1-packageplane.20260927.1.nupkg',
               'packageId': 'Chummer.Run.Registry',
               'project': 'Chummer.Run.Registry/Chummer.Run.Registry.csproj',
               'repository': 'https://github.com/ArchonMegalon/chummer6-hub-registry.git',
               'sha256': '7472fc5cc37257a4a2dac512a5fe6ce682c87e18810641d2094d8098ee0528ea',
               'sizeBytes': 345254,
               'version': '0.1.1-packageplane.20260927.1'},
              {'commit': 'fdd5aaa8dd32922aa3e6d0a14d5b592bc15333a9',
               'fileName': 'Chummer.Play.Contracts.0.1.1-packageplane.20260927.1.nupkg',
               'packageId': 'Chummer.Play.Contracts',
               'project': 'Chummer.Play.Contracts/Chummer.Play.Contracts.csproj',
               'repository': 'https://github.com/ArchonMegalon/chummer6-hub.git',
               'sha256': 'f229b3754be13ee7d1ff2b231673ff7021c21d5f4a1d02dc2ae555a2073f19b7',
               'sizeBytes': 322516,
               'version': '0.1.1-packageplane.20260927.1'},
              {'commit': 'fdd5aaa8dd32922aa3e6d0a14d5b592bc15333a9',
               'fileName': 'Chummer.Run.Contracts.0.1.1-packageplane.20260927.1.nupkg',
               'packageId': 'Chummer.Run.Contracts',
               'project': 'Chummer.Run.Contracts/Chummer.Run.Contracts.csproj',
               'repository': 'https://github.com/ArchonMegalon/chummer6-hub.git',
               'sha256': '002dbe7ccf56cc306d9fecd048d6c3025481547b0bf082b94ceac5bc6d563f30',
               'sizeBytes': 1862480,
               'version': '0.1.1-packageplane.20260927.1'}]}
CORE_RUNTIME_SOURCE_COMMIT = '0957b576738163f20795b2b27f521de664b0c8c1'
CORE_RUNTIME_RECIPE_COMMIT = '36404489a9caf473d18447ee0aee67bcf925b0cc'
CORE_RUNTIME_PACKAGE_VERSION = '0.0.0-packageplane.candidate.v20270101.330.sh0957b57673816'
CORE_RUNTIME_PUBLIC_BUNDLE_SHA256 = '9b140a3157e08d8cb3b2657f195080f518c5103ea18adf77520fae221c4d8d3c'
CORE_RUNTIME_PUBLIC_BUNDLE_SIZE_BYTES = 19973108
EXPECTED_CORE_RUNTIME_FEED_METADATA = {'inventoryContract': 'chummer-core.runtime-package-inventory/v1',
 'inventoryFileName': 'chummer-core-runtime-packages.inventory.json',
 'inventorySha256': '478f310e5bbe9878923cac999b61bb30415af495817d2bf9f83ea8a7d05ec2d3',
 'lockContract': 'chummer-core.runtime-package-plane-lock/v1',
 'lockFileName': 'runtime-package-plane.lock.json',
 'lockSha256': '1e8bafb2b6ecd59f2bfe4a88cabc86845edf59b6bc9a69cb92269264e2579379',
 'packageRecipeCommit': '36404489a9caf473d18447ee0aee67bcf925b0cc',
 'packageVersion': '0.0.0-packageplane.candidate.v20270101.330.sh0957b57673816',
 'receiptContract': 'chummer-core.no-siblings-package-plane/v3',
 'receiptFileName': 'no-siblings.v3.receipt.json',
 'receiptSha256': 'f6c32a4005418d0b9bd1578c442d620e9708dd1278fdbcf978b878da55e90804',
 'repository': 'https://github.com/ArchonMegalon/chummer6-core.git',
 'runtimeSourceCommit': '0957b576738163f20795b2b27f521de664b0c8c1'}
EXPECTED_CORE_RUNTIME_PACKAGES = {'Chummer.Engine.Contracts': ('Chummer.Contracts/Chummer.Contracts.csproj',
                              'Chummer.Engine.Contracts.0.0.0-packageplane.candidate.v20270101.330.sh0957b57673816.nupkg',
                              'df41e5a33788eabc260208589c0894e6986571a396b184ec04944b0c9b908e36',
                              4016573),
 'Chummer.Application': ('Chummer.Application/Chummer.Application.csproj',
                         'Chummer.Application.0.0.0-packageplane.candidate.v20270101.330.sh0957b57673816.nupkg',
                         '13156bae454947781b0ebdf8ce3ccaa3bd07d4d719660e1d1c8e71dfe622e0f5',
                         3373853),
 'Chummer.Rulesets.Hosting': ('Chummer.Rulesets.Hosting/Chummer.Rulesets.Hosting.csproj',
                              'Chummer.Rulesets.Hosting.0.0.0-packageplane.candidate.v20270101.330.sh0957b57673816.nupkg',
                              '330cdce151ab200fa4d437a16749546cc79239c864666b4be17875fd3628c720',
                              14391),
 'Chummer.Rulesets.Sr5': ('Chummer.Rulesets.Sr5/Chummer.Rulesets.Sr5.csproj',
                          'Chummer.Rulesets.Sr5.0.0.0-packageplane.candidate.v20270101.330.sh0957b57673816.nupkg',
                          '7a4e7b4d4b01ba19371648f56cb3e085d147273d10a9fa38202dfa507cf5e470',
                          31873),
 'Chummer.Rulesets.Sr6': ('Chummer.Rulesets.Sr6/Chummer.Rulesets.Sr6.csproj',
                          'Chummer.Rulesets.Sr6.0.0.0-packageplane.candidate.v20270101.330.sh0957b57673816.nupkg',
                          '5a07f157ae5086fdee4f3b60c02d59cb1c962f416f94c845ee63223346e1e01a',
                          153824),
 'Chummer.Infrastructure': ('Chummer.Infrastructure/Chummer.Infrastructure.csproj',
                            'Chummer.Infrastructure.0.0.0-packageplane.candidate.v20270101.330.sh0957b57673816.nupkg',
                            '9bc1cb3d1d1a8f929434d9b903f03177473b52a8ed405b8dd65b56d5ee2d23df',
                            4368413),
 'Chummer.Rulesets.Sr4': ('Chummer.Rulesets.Sr4/Chummer.Rulesets.Sr4.csproj',
                          'Chummer.Rulesets.Sr4.0.0.0-packageplane.candidate.v20270101.330.sh0957b57673816.nupkg',
                          '47e7ea697adda6061cc5d8a31fe4210bc8c7c9ef0287c4000946de056f1910fa',
                          34068),
 'Chummer.Engine.GmCharacterEdits': ('Chummer.GmCharacterEdits/Chummer.GmCharacterEdits.csproj',
                                     'Chummer.Engine.GmCharacterEdits.0.0.0-packageplane.candidate.v20270101.330.sh0957b57673816.nupkg',
                                     '14e23f12ed6509d2ba701c1829a63e06094a103f9fdb74daee8103338240da98',
                                     7938358)}
EXPECTED_CURRENT_OWNER_CONTRACT_FEED_SHA256 = (
    "4c8e2fef141cbd1faf696a1d304bd4216bdd83f9273a82153858fe82518a7d2e"
)
EXPECTED_CURRENT_OWNER_CONTRACT_PACKAGE_IDS = frozenset(
    {
        "Chummer.Engine.Contracts",
        "Chummer.Hub.Registry.Contracts",
        "Chummer.Play.Contracts",
        "Chummer.Run.Contracts",
    }
)
EXPECTED_WINDOWS_RUNTIME_PACKAGES = (
    {
        "fileName": "microsoft.netcore.app.runtime.win-x64.10.0.3.nupkg",
        "packageId": "Microsoft.NETCore.App.Runtime.win-x64",
        "sha256": "ab861ec8530982a04d4ed6e1675c1fcf1ca5603d0435159b71fbeaacb9c455ef",
        "sizeBytes": 40074136,
        "source": "https://api.nuget.org/v3-flatcontainer/microsoft.netcore.app.runtime.win-x64/10.0.3/microsoft.netcore.app.runtime.win-x64.10.0.3.nupkg",
        "version": "10.0.3",
    },
    {
        "fileName": "microsoft.aspnetcore.app.runtime.win-x64.10.0.3.nupkg",
        "packageId": "Microsoft.AspNetCore.App.Runtime.win-x64",
        "sha256": "4dd1ba27142e6cfdebfff4d2bfda9da2f9fd0198d26a25a0c31b3fcb6a57e840",
        "sizeBytes": 12795776,
        "source": "https://api.nuget.org/v3-flatcontainer/microsoft.aspnetcore.app.runtime.win-x64/10.0.3/microsoft.aspnetcore.app.runtime.win-x64.10.0.3.nupkg",
        "version": "10.0.3",
    },
    {
        "fileName": "microsoft.netcore.app.host.win-x64.10.0.3.nupkg",
        "packageId": "Microsoft.NETCore.App.Host.win-x64",
        "sha256": "191a97bcf1dc318cc3027f3c0a96d5424e1052b0eb752bb2fff02996a33e5f90",
        "sizeBytes": 5781842,
        "source": "https://api.nuget.org/v3-flatcontainer/microsoft.netcore.app.host.win-x64/10.0.3/microsoft.netcore.app.host.win-x64.10.0.3.nupkg",
        "version": "10.0.3",
    },
)
EXPECTED_WINDOWS_RUNTIME_PACKAGE_SIZES = {
    row["fileName"]: row["sizeBytes"] for row in EXPECTED_WINDOWS_RUNTIME_PACKAGES
}
HUB_CANONICAL_PACKAGE_IDS = frozenset(
    row["packageId"] for row in EXPECTED_HUB_CANONICAL_FEED["packages"]
)
CANONICAL_ENGINE_CONTRACTS_VERSION = (
    CORE_RUNTIME_PACKAGE_VERSION
)
CANONICAL_HUB_CONTRACTS_VERSION = "0.1.1-packageplane.20260927.1"
FOCUSED_CAREER_ADVANCE_TEST_PROJECT = (
    "Chummer.Product.UnitTests/Chummer.Product.UnitTests.csproj"
)
FOCUSED_CAREER_ADVANCE_TEST_FILES = (
    "Chummer.Tests/Presentation/CareerFreeSkillRatingTests.cs|"
    "Chummer.Tests/Presentation/CareerActiveSkillAdvanceParityTests.cs|"
    "Chummer.Tests/Presentation/CareerAttributeAdvanceParityTests.cs|"
    "Chummer.Tests/Presentation/CareerKnowledgeSkillAdvanceParityTests.cs|"
    "Chummer.Tests/Presentation/CareerSkillGroupAdvanceParityTests.cs|"
    "Chummer.Tests/Presentation/CareerSkillSpecializationParityTests.cs|"
    "Chummer.Tests/Presentation/CareerWeaponFireParityTests.cs"
)
FOCUSED_CAREER_ADVANCE_TEST_FILTER = (
    "FullyQualifiedName~CareerFreeSkillRatingTests|"
    "FullyQualifiedName~CareerActiveSkillAdvanceParityTests|"
    "FullyQualifiedName~CareerAttributeAdvanceParityTests|"
    "FullyQualifiedName~CareerKnowledgeSkillAdvanceParityTests|"
    "FullyQualifiedName~CareerSkillGroupAdvanceParityTests|"
    "FullyQualifiedName~CareerSkillSpecializationParityTests|"
    "FullyQualifiedName~CareerWeaponFireParityTests"
)
FOCUSED_CAREER_ADVANCE_MINIMUM_TESTS = 57
FOCUSED_OVERVIEW_TEST_PROJECT = "Chummer.Product.UnitTests/Chummer.Product.UnitTests.csproj"
FOCUSED_OVERVIEW_TEST_FILE = "Chummer.Tests/Presentation/WorkspaceOverviewLoaderTests.cs"
FOCUSED_OVERVIEW_OWNER_TEST_FILE = "Chummer.Tests/Presentation/WorkspaceRecoveryOwnerTests.cs"
FOCUSED_OVERVIEW_TEST_FILTER = "FullyQualifiedName~WorkspaceOverviewLoaderTests"
FOCUSED_OVERVIEW_MINIMUM_TESTS = 39
FOCUSED_CONTINUATION_TEST_PROJECT = "Chummer.Product.UnitTests/Chummer.Product.UnitTests.csproj"
FOCUSED_CONTINUATION_TEST_FILE = "Chummer.Tests/InProcessWorkspaceContinuationTests.cs"
FOCUSED_CONTINUATION_TEST_FILTER = "FullyQualifiedName~InProcessWorkspaceContinuationTests"
FOCUSED_CONTINUATION_MINIMUM_TESTS = 19
FOCUSED_OWNER_SHELL_TEST_PROJECT = "Chummer.Product.UnitTests/Chummer.Product.UnitTests.csproj"
FOCUSED_OWNER_SHELL_TEST_FILE = "Chummer.Tests/InProcessShellOwnerContextTests.cs"
FOCUSED_OWNER_SHELL_TEST_FILTER = "FullyQualifiedName~InProcessShellOwnerContextTests"
FOCUSED_OWNER_SHELL_MINIMUM_TESTS = 26
# Owner-regression classes require separate minimum gates: a missing class
# must not be hidden by another class's data rows or the full-suite total.
FOCUSED_EXISTING_OWNER_REGRESSION_TESTS = (
    ("InProcessChummerClientRulesetPluginTests", "Chummer.Tests/InProcessChummerClientRulesetPluginTests.cs", 89),
    ("ShellBootstrapDataProviderTests", "Chummer.Tests/Presentation/ShellBootstrapDataProviderTests.cs", 27),
    ("ShellPresenterTests", "Chummer.Tests/Presentation/ShellPresenterTests.cs", 80),
    ("WorkspaceSessionActivationServiceTests", "Chummer.Tests/Presentation/WorkspaceSessionActivationServiceTests.cs", 5),
    ("WorkspaceSessionPresenterTests", "Chummer.Tests/Presentation/WorkspaceSessionPresenterTests.cs", 23),
    ("WorkspaceViewStateStoreTests", "Chummer.Tests/Presentation/WorkspaceViewStateStoreTests.cs", 6),
    ("RestartSafeWorkspacePersistenceTests", "Chummer.Tests/RestartSafeWorkspacePersistenceTests.cs", 1),
    ("WorkspaceOverviewFinalizationOwnerTests", "Chummer.CreationWizard.Presentation.Tests/WorkspaceOverviewFinalizationOwnerTests.cs", 65),
    ("Sr5LocalPlayConsumerTests", "Chummer.Tests/Presentation/Sr5LocalPlayConsumerTests.cs", 10),
    ("InProcessLocalRosterTests", "Chummer.Tests/InProcessLocalRosterTests.cs", 6),
    ("WorkspaceRuleEnvironmentStartupTests", "Chummer.Tests/WorkspaceRuleEnvironmentStartupTests.cs", 2),
    ("WorkspaceTransferCompatibilityTests", "Chummer.Tests/WorkspaceTransferCompatibilityTests.cs", 13),
)
# The sealed baseline already contains the 19 base overview cases. Newly linked
# continuation (19), shell owner (26), recovery (20), and older regressions (213)
# increase its 467-case floor without counting those base overview cases twice.
# Two diagnostic-fencing regressions additionally reject foreign installations
# and stale owner-transition revisions without overwriting persisted state.
# The finalization/qualities owner-routing class adds 60 cases to that 747-case floor,
# including ten method-specific restore, ten operation-scoped overview, and
# thirteen Foundation shared-read/method-exclusion cases.
# Local adoption adds three cache/roster cases and four same-ID overview cases.
# Two Lifestyle admission regressions cover missing/changed runtime owner stamps.
# Finish-character links 102 completion cases and adds nine overview cases.
# Core attribute-total preservation adds six SR5/SR6 build and overview cases.
# Seven Play, six roster, two startup and thirteen transfer cases are linked.
# The shared full-suite floor is also enforced by the pinned manual runner.
# Focused class minimums and exact source counts track additions independently.
# SR5 gear adds six store, twelve restart, twelve catalog and seven picker cases.
# Desktop integration adds 86 quote, attribute, import and recovery cases.
FULL_PRODUCT_TEST_MINIMUM_TESTS = 1121
PRODUCT_TEST_ASSEMBLY = (
    "Chummer.Product.UnitTests/bin/Release/net10.0/Chummer.Product.UnitTests.dll"
)
CREATION_INITIAL_AUTHORITY_BUDGET_SECONDS = 90
EXPECTED_EXTERNAL_PACKAGE_COUNT = 87
HISTORICAL_SEALED_LOCK_SHA256 = "e4515d70e37b7f36e3ba14ecaddda173e6e948c74990881664b9d2cb3f512251"
PREVIOUS_EXTERNAL_AUTHORITY_SHA256 = "cd1054a9eeb9e36cbb5223c91d1e259746c848a41bc55c98fab1da5d355422a7"
EXPECTED_EXTERNAL_AUTHORITY_SHA256 = "165f7f3f3248f4f464e47175f0aa012bfde146cec385d7763eca0b451bbc48e0"
SERVICED_EXTENSIONS = {
    "Microsoft.Extensions.DependencyInjection.Abstractions": "21dad509c3aadc685fbc2582c0025cd47b8e8aac3e22298c427b6a88e8713b9a",
    "Microsoft.Extensions.Options": "4f90d08579dc7791da395cfa5943823d4f8f8e031150250e0ed5a2a8d1998680",
    "Microsoft.Extensions.Primitives": "940c23bf8d7b27a99bbcb2b2dd07de4f93914e24cfa0494c8bfb921350913ff4",
    "Microsoft.Extensions.Validation": "b9b730c27cb41be2eb9a1a3d2e1d2315edd594d2600c3d12a63f170dac30cd25"
}
WINDOWS_PUBLISH_PROJECT = "Chummer.Avalonia/Chummer.Avalonia.csproj"
WINDOWS_PUBLISH_FRAMEWORK = "net10.0"
WINDOWS_PUBLISH_RID = "win-x64"
REQUIRED_WINDOWS_PUBLISH_ASSETS = frozenset(
    {
        "Chummer.Avalonia.deps.json",
        "Chummer.Avalonia.dll",
        "Chummer.Avalonia.exe",
        "Chummer.Avalonia.runtimeconfig.json",
    }
)
CANONICAL_PACKAGE_PLANE_LOCK = Path("config/package-plane.lock.json")
TRUSTED_BASH = Path("/usr/bin/bash").resolve(strict=True)
TRUSTED_GIT = Path("/usr/bin/git").resolve(strict=True)
TRUSTED_PYTHON3 = Path("/usr/bin/python3").resolve(strict=True)
TRUSTED_SYSTEM_PATH = "/usr/bin:/bin"
EXPECTED_BUILD_PROJECTS = (
    "Chummer.Presentation/Chummer.Presentation.csproj",
    "Chummer.Desktop.Runtime/Chummer.Desktop.Runtime.csproj",
    "Chummer.Workspaces.Postgres/Chummer.Workspaces.Postgres.csproj",
    "Chummer.Avalonia/Chummer.Avalonia.csproj",
    "Chummer.Blazor.Desktop/Chummer.Blazor.Desktop.csproj",
)
EXPECTED_TEST_PROJECTS = (
    "Chummer.Product.UnitTests/Chummer.Product.UnitTests.csproj",
)
CREATION_WIZARD_TEST_FILES = (
    "CharacterCreationContactsInteractionPresenterTests.cs",
    "CharacterCreationFoundationInteractionPresenterTests.cs",
    "CharacterCreationGearInteractionPresenterTests.cs",
    "CharacterCreationMagicResonanceTestFixture.cs",
    "CharacterCreationMagicResonanceWorkflowTests.cs",
    "CharacterCreationWizardDesktopSessionTests.cs",
    "CharacterCreationWizardPresentationTests.cs",
    "NewRunnerBuildMethodTests.cs",
    "OriginStoryDecisionTextTests.cs",
    "WorkspaceOverviewFinalizationOwnerTests.cs",
    "WorkspaceOverviewPreparationTests.cs",
    "CharacterCreationLoadoutInteractionPresenterTests.cs",
    "CompletionKarmaRecommendationBuilderTests.cs",
    "CompletionKarmaRecommendationBuilderTests.Qualities.cs",
    "CompletionLoadoutRecommendationBuilderTests.Equipment.cs",
    "CompletionLoadoutRecommendationBuilderTests.SavedLoadout.cs",
    "CompletionLoadoutRecommendationBuilderTests.cs",
    "CompletionMagicRecommendationBuilderTests.cs",
    "CompletionRecommendationBuilderTests.cs",
    "CompletionRecommendationPlanningReuseTests.cs",
    "CompletionRecommendationTestFixture.cs",
    "CompletionResourceRecommendationBuilderTests.cs",
)
EXPECTED_TEST_COMPILE_ITEMS = {
    "../Chummer.Tests/WorkspaceTransferCompatibilityTests.cs": "WorkspaceTransferCompatibilityTests.cs",
    "../Chummer.Tests/WorkspaceRuleEnvironmentStartupTests.cs": "WorkspaceRuleEnvironmentStartupTests.cs",
    "../Chummer.Tests/InProcessLocalRosterTests.cs": "InProcessLocalRosterTests.cs",
    "DesktopUpdateArtifactTests.cs": None,
    "CreationWizardCoreProjectionTests.cs": None,
    "../Chummer.CreationWizard.CoreProjection.Tests/CoreCreationProjectionScenario.cs": "CreationWizard/CoreCreationProjectionScenario.cs",
    "../Chummer.Tests/DesktopCrashRuntimeTests.cs": "DesktopCrashRuntimeTests.cs",
    "../Chummer.Tests/DesktopInstallLinkingRuntimeTests.cs": "DesktopInstallLinkingRuntimeTests.cs",
    "../Chummer.Tests/DesktopPreferenceRuntimeTests.cs": "DesktopPreferenceRuntimeTests.cs",
    "../Chummer.Tests/DesktopStartupSmokeRuntimeTests.cs": "DesktopStartupSmokeRuntimeTests.cs",
    "../Chummer.Tests/DesktopUpdateRuntimeTests.cs": "DesktopUpdateRuntimeTests.cs",
    "../Chummer.Tests/InProcessWorkspaceContinuationTests.cs": "InProcessWorkspaceContinuationTests.cs",
    "../Chummer.Tests/InProcessCareerQualityTests.cs": "InProcessCareerQualityTests.cs",
    "../Chummer.Tests/ServiceCollectionDesktopRuntimeExtensionsTests.cs": "ServiceCollectionDesktopRuntimeExtensionsTests.cs",
    "../Chummer.Tests/Presentation/CareerRewardRecoveryStoreTests.cs": "Presentation/CareerRewardRecoveryStoreTests.cs",
    "../Chummer.Tests/InProcessShellOwnerContextTests.cs": "InProcessShellOwnerContextTests.cs",
    "../Chummer.Tests/Presentation/WorkspaceRecoveryOwnerTests.cs": "Presentation/WorkspaceRecoveryOwnerTests.cs",
    "../Chummer.Tests/InProcessChummerClientRulesetPluginTests.cs": "InProcessChummerClientRulesetPluginTests.cs",
    "../Chummer.Tests/Presentation/ShellBootstrapDataProviderTests.cs": "Presentation/ShellBootstrapDataProviderTests.cs",
    "../Chummer.Tests/Presentation/ShellPresenterTests.cs": "Presentation/ShellPresenterTests.cs",
    "../Chummer.Tests/Presentation/WorkspaceSessionActivationServiceTests.cs": "Presentation/WorkspaceSessionActivationServiceTests.cs",
    "../Chummer.Tests/Presentation/WorkspaceSessionPresenterTests.cs": "Presentation/WorkspaceSessionPresenterTests.cs",
    "../Chummer.Tests/Presentation/WorkspaceViewStateStoreTests.cs": "Presentation/WorkspaceViewStateStoreTests.cs",
    "../Chummer.Tests/RestartSafeWorkspacePersistenceTests.cs": "RestartSafeWorkspacePersistenceTests.cs",
    "../Chummer.Tests/Presentation/CareerActiveSkillAdvanceParityTests.cs": "Presentation/CareerActiveSkillAdvanceParityTests.cs",
    "../Chummer.Tests/Presentation/CareerFreeSkillRatingTests.cs": "Presentation/CareerFreeSkillRatingTests.cs",
    "../Chummer.Tests/Presentation/CareerAttributeAdvanceParityTests.cs": "Presentation/CareerAttributeAdvanceParityTests.cs",
    "../Chummer.Tests/Presentation/CareerKnowledgeSkillAdvanceParityTests.cs": "Presentation/CareerKnowledgeSkillAdvanceParityTests.cs",
    "../Chummer.Tests/Presentation/CareerSkillGroupAdvanceParityTests.cs": "Presentation/CareerSkillGroupAdvanceParityTests.cs",
    "../Chummer.Tests/Presentation/CareerSkillSpecializationParityTests.cs": "Presentation/CareerSkillSpecializationParityTests.cs",
    "../Chummer.Tests/Presentation/CareerWeaponFireParityTests.cs": "Presentation/CareerWeaponFireParityTests.cs",
    "../Chummer.Tests/Presentation/Sr5LocalPlayConsumerTests.cs": "Presentation/Sr5LocalPlayConsumerTests.cs",
    "../Chummer.Tests/Presentation/Sr5LocalPlayJournalCapacityTests.cs": "Presentation/Sr5LocalPlayJournalCapacityTests.cs",
    "../Chummer.Tests/Presentation/Sr5LocalPlayPresenterIsolationTests.cs": "Presentation/Sr5LocalPlayPresenterIsolationTests.cs",
    "../Chummer.Tests/Presentation/CharacterOverviewPresenterTests.cs": "Presentation/CharacterOverviewPresenterTests.cs",
    "../Chummer.Tests/Presentation/CareerGearPurchaseRecoveryStoreTests.cs": "Presentation/CareerGearPurchaseRecoveryStoreTests.cs",
    "../Chummer.Tests/Presentation/CareerGearPurchaseRestartVisibilityTests.cs": "Presentation/CareerGearPurchaseRestartVisibilityTests.cs",
    "../Chummer.Tests/Presentation/GearCatalogAsyncLoadPresenterTests.cs": "Presentation/GearCatalogAsyncLoadPresenterTests.cs",
    "../Chummer.Tests/Presentation/CareerManualKarmaSr6OrdinaryRouteTests.cs": "Presentation/CareerManualKarmaSr6OrdinaryRouteTests.cs",
    "../Chummer.Tests/Presentation/GearCatalogStreamingHygieneTests.cs": "Presentation/GearCatalogStreamingHygieneTests.cs",
    "../Chummer.Tests/Presentation/GearQuoteGovernanceTests.cs": "Presentation/GearQuoteGovernanceTests.cs",
    "../Chummer.Tests/Presentation/GearQuoteGovernanceMatrixTests.cs": "Presentation/GearQuoteGovernanceMatrixTests.cs",
    "../Chummer.Tests/Presentation/Sr6LocalPlayAdmissionTests.cs": "Presentation/Sr6LocalPlayAdmissionTests.cs",
    "../Chummer.Tests/Presentation/Sr6RecoveryVerificationTests.cs": "Presentation/Sr6RecoveryVerificationTests.cs",
    "../Chummer.Tests/Presentation/GearPurchaseDialogFeedSeamTests.cs": "Presentation/GearPurchaseDialogFeedSeamTests.cs",
    "../Chummer.Tests/Presentation/CharacterCreationLifestylesOwnerTests.cs": "Presentation/CharacterCreationLifestylesOwnerTests.cs",
    "../Chummer.Tests/Presentation/WorkspaceOverviewLoaderTests.cs": "Presentation/WorkspaceOverviewLoaderTests.cs",
    "../Chummer.Tests/Presentation/WorkspaceXmlMutationCatalogTests.cs": "Presentation/WorkspaceXmlMutationCatalogTests.cs",
    **{
        f"../Chummer.CreationWizard.Presentation.Tests/{name}": f"CreationWizard/{name}"
        for name in CREATION_WIZARD_TEST_FILES
    },
}
# Exact reviewed owner-context integration inputs; no directory/glob authority.
# Source membership authenticates bytes, not test execution or package publication.
OWNER_CONTEXT_SOURCE_FILES = frozenset(
    {
        "Chummer.Desktop.Runtime/InProcessChummerClient.LocalRoster.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.DisplayObservation6178.cs",
        "Chummer.Tests/InProcessLocalRosterTests.cs",
        "Chummer.Desktop.Runtime/WorkspaceOwnerLeaseAdmission.cs",
        "Chummer.Presentation/IOwnerBoundWorkspaceDisplayObservationClient.cs",
        "Chummer.Presentation/WorkspaceRuleEnvironmentReader.cs",
        "Chummer.Presentation/WorkspaceTransferHttpRetry.cs",
        "Chummer.Tests/WorkspaceTransferCompatibilityTests.cs",
        "Chummer.Desktop.Runtime/WorkspaceRuleEnvironmentClient.cs",
        "Chummer.Presentation/IOwnerBoundWorkspaceRuleEnvironmentClient.cs",
        "Chummer.Tests/WorkspaceRuleEnvironmentStartupTests.cs",
        "Chummer.Tests/Chummer.Tests.csproj",
        "Chummer.Desktop.Runtime/InProcessSessionClient.Ammunition5706.cs",
        "Chummer.Presentation/ISessionClient.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayJournal.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayModels.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.Ammunition5706.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.Casting.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.DroneAttack.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.ElementalFollowups.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.Melee.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.SustainingEffects.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.Threading.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayProjectionFailure.cs",
        "Chummer.Tests/Presentation/Sr5LocalPlayConsumerTests.cs",
        "Chummer.Tests/Presentation/Sr5LocalPlayJournalCapacityTests.cs",
        "Chummer.Tests/Presentation/Sr5LocalPlayPresenterIsolationTests.cs",
        "Chummer.Desktop.Runtime/DesktopInstallLinkingRuntime.cs",
        "Chummer.Desktop.Runtime/DesktopInstallOwnerContextAccessor.cs",
        "Chummer.Desktop.Runtime/GrantBoundDesktopWorkspaceRoamingSync.cs",
        "Chummer.Desktop.Runtime/IDesktopWorkspaceRoamingSync.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.OutputOwnerContext.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.CareerQuality.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.PersistenceOwnerContext.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.ShellOwnerContext.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.cs",
        "Chummer.Desktop.Runtime/InProcessSessionClient.cs",
        "Chummer.Desktop.Runtime/ServiceCollectionDesktopRuntimeExtensions.cs",
        "Chummer.Presentation/IOwnerBoundWorkspaceMutationClient.cs",
        "Chummer.Presentation/IOwnerBoundWorkspaceOutputClient.cs",
        "Chummer.Presentation/IOwnerBoundWorkspacePersistenceClient.cs",
        "Chummer.Presentation/Overview/CareerReputationEditRequest.cs",
        "Chummer.Presentation/Overview/CharacterCreationContactsInteractionPresenter.cs",
        "Chummer.Presentation/Overview/CharacterCreationLifestylesInteractionPresenter.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.Commands.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.Persistence.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.StoredDeletion.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.Workspace.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.WorkspaceMutations.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.WorkspaceRendering.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.cs",
        "Chummer.Presentation/Overview/DesktopDialogModels.cs",
        "Chummer.Presentation/Overview/IOwnerBoundWorkspaceCleanupPresenter.cs",
        "Chummer.Presentation/Overview/IWorkspaceOverviewLifecycleCoordinator.cs",
        "Chummer.Presentation/Overview/IWorkspaceOverviewLoader.cs",
        "Chummer.Presentation/Overview/IWorkspacePersistenceService.cs",
        "Chummer.Presentation/Overview/IWorkspaceRemoteCloseService.cs",
        "Chummer.Presentation/Overview/IWorkspaceSectionRenderer.cs",
        "Chummer.Presentation/Overview/IWorkspaceSessionActivationService.cs",
        "Chummer.Presentation/Overview/IWorkspaceSessionPresenter.cs",
        "Chummer.Presentation/Overview/IWorkspaceViewStateStore.cs",
        "Chummer.Presentation/Overview/OverviewFeedbackProvenance.cs",
        "Chummer.Presentation/Overview/WorkspaceOutputBinding.cs",
        "Chummer.Presentation/Overview/WorkspaceOverviewLifecycleCoordinator.StoredDeletion.cs",
        "Chummer.Presentation/Overview/WorkspaceOverviewLoader.cs",
        "Chummer.Presentation/Overview/WorkspacePersistenceService.cs",
        "Chummer.Presentation/Overview/WorkspaceRecoveryComposition.cs",
        "Chummer.Presentation/Overview/WorkspaceRecoveryPayloadStore.OwnerContext.cs",
        "Chummer.Presentation/Overview/WorkspaceRecoveryPayloadStore.cs",
        "Chummer.Presentation/Overview/WorkspaceRemoteCloseService.cs",
        "Chummer.Presentation/Overview/WorkspaceSectionRenderer.cs",
        "Chummer.Presentation/Overview/WorkspaceSessionActivationService.cs",
        "Chummer.Presentation/Overview/WorkspaceSessionPresenter.OwnerContext.cs",
        "Chummer.Presentation/Overview/WorkspaceSessionPresenter.cs",
        "Chummer.Presentation/Overview/WorkspaceSessionState.cs",
        "Chummer.Presentation/Overview/WorkspaceViewStateStore.cs",
        "Chummer.Presentation/Shell/IOwnerBoundShellStateClient.cs",
        "Chummer.Presentation/Shell/IShellBootstrapDataProvider.cs",
        "Chummer.Presentation/Shell/IShellPresenter.cs",
        "Chummer.Presentation/Shell/ShellBootstrapDataProvider.cs",
        "Chummer.Presentation/Shell/ShellOverviewFeedback.cs",
        "Chummer.Presentation/Shell/ShellPresenter.cs",
        "Chummer.Presentation/Shell/ShellState.cs",
        "Chummer.Presentation/Shell/ShellWorkspaceContextSynchronization.cs",
        "Chummer.Tests/InProcessChummerClientRulesetPluginTests.cs",
        "Chummer.Tests/InProcessCareerQualityTests.cs",
        "Chummer.Tests/ServiceCollectionDesktopRuntimeExtensionsTests.cs",
        "Chummer.Tests/InProcessShellOwnerContextTests.cs",
        "Chummer.Tests/Presentation/ShellBootstrapDataProviderTests.cs",
        "Chummer.Tests/Presentation/ShellPresenterTests.cs",
        "Chummer.Tests/Presentation/WorkspaceOverviewLoaderTests.cs",
        "Chummer.Tests/Presentation/WorkspaceRecoveryOwnerTests.cs",
        "Chummer.Tests/Presentation/WorkspaceSessionActivationServiceTests.cs",
        "Chummer.Tests/Presentation/WorkspaceSessionPresenterTests.cs",
        "Chummer.Tests/Presentation/WorkspaceViewStateStoreTests.cs",
        "Chummer.Tests/RestartSafeWorkspacePersistenceTests.cs",
        "Chummer.Tests/WorkspaceRevisionHttpBoundaryTests.cs",
        "Chummer.Presentation/Creation/CompletionAnalysisProgress.cs",
        "Chummer.Presentation/Creation/CompletionAssistantModels.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Equipment.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Karma.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Karma.Qualities.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Karma.Search.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Loadout.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Magic.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.ResourceAdvice.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Resources.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.cs",
        "Chummer.Presentation/Overview/CharacterCreationLoadoutInteractionPresenter.cs",
    }
)
# Exact shared wizard source and portable observation fixtures.
# Membership authenticates bytes; it does not claim compiled/native acceptance.
WIZARD_SOURCE_FILES = frozenset(
    {
        "Chummer.Desktop.Runtime/InProcessChummerClient.WizardMutation.cs",
        "Chummer.Presentation/IOwnerBoundWorkspacePersistenceClient.cs",
        "Chummer.Presentation/IWorkspaceWizardMutationClient.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.ConditionMonitor.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.SaveObservation.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.WizardMutation.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.WorkspaceMutations.cs",
        "Chummer.Presentation/Overview/ConditionMonitorEditorState.cs",
        "Chummer.Presentation/Overview/WorkspaceXmlMutationCatalog.cs",
        "tests/Chummer.CommonWizard.ObservationTests/Chummer.CommonWizard.ObservationTests.csproj",
        "tests/Chummer.CommonWizard.ObservationTests/Program.cs",
        "tests/Chummer.CommonWizard.ObservationTests/README.md",
        "tests/Chummer.ConditionWizard.ObservationTests/Chummer.ConditionWizard.ObservationTests.csproj",
        "tests/Chummer.ConditionWizard.ObservationTests/Program.cs",
        "tests/Chummer.ConditionWizard.ObservationTests/README.md",
    }
)

EXPECTED_CONSUMER_SOURCE_FILES = frozenset(
    {
        *WIZARD_SOURCE_FILES,
        # UI #609: exact online visibility and settings integration sources.
        "Chummer.Avalonia/DesktopAnarchyWindow.cs",
        "Chummer.Avalonia/DesktopBlackLedgerWindow.cs",
        "Chummer.Avalonia/DesktopDialogWindow.axaml.cs",
        "Chummer.Avalonia/DesktopGhostwireWindow.cs",
        "Chummer.Avalonia/DesktopHomeWindow.cs",
        "Chummer.Avalonia/DesktopHorizonWorkbenchLauncher.cs",
        "Chummer.Avalonia/DesktopHorizonsWindow.cs",
        "Chummer.Avalonia/DesktopRunControlWindow.cs",
        "Chummer.Avalonia/DesktopRunsiteWindow.cs",
        "Chummer.Avalonia/DesktopTablePulseWindow.cs",
        "Chummer.Presentation/Overview/DesktopPreferenceState.cs",
        "Chummer.Presentation/Overview/OverviewCommandPolicy.cs",
        "Chummer.Tests/Presentation/DesktopHorizonsWindowTests.cs",
        "Chummer.Tests/Presentation/OverviewCommandPolicyTests.cs",

        "Chummer.Avalonia/CharacterOverviewViewModelAdapter.cs",
        "Chummer.Avalonia/DesktopCharacterFileReader.cs",
        "Chummer.Tests/Presentation/CharacterOverviewViewModelAdapterTests.cs",
        # The roaming ledger regression holds the active lease from another process.
        "Chummer.Desktop.Runtime.Tests/Chummer.Desktop.Runtime.Tests.csproj",
        "Chummer.Desktop.Runtime.Tests/GrantBoundRoamingSyncLedgerTests.cs",
        # The Windows amended-character journey reads both exported files.
        "Chummer.Avalonia/AmendedRunnerExportCheck.cs",
        "Chummer.Desktop.Runtime/DesktopMouseFirstJourneyRuntime.cs",
        "Chummer.Tests/Presentation/DesktopMouseFirstJourneyRuntimeTests.cs",
        # Exact SR6 recovery and desktop interaction inputs reviewed in this recipe.
        "Chummer.Avalonia/DesktopCoreContentRootResolver.cs",
        "Chummer.Presentation/Content/CoreContentRootDiscovery.cs",
        "Chummer.CreationWizard.Presentation.Tests/CharacterCreationCoreContentBundleTests.cs",
        "scripts/build-core-content-bundle.py",
        "Chummer.Avalonia/Controls/SectionHostControl.axaml.cs",
        "Chummer.Avalonia/Controls/Sr6CareerAttributeAdvanceWindow.cs",
        "Chummer.Avalonia/Creation/CreationQualitiesReviewWindow.cs",
        "Chummer.Avalonia/Creation/CreationSkillsAllocationWindow.cs",
        "Chummer.Avalonia/DesktopMouseFirstJourneyRunner.cs",
        "Chummer.Avalonia/MainWindow.CareerEdit.cs",
        "Chummer.Avalonia/MainWindow.InteractionCoordinator.cs",
        "Chummer.Avalonia/MainWindow.axaml.cs",
        "Chummer.Desktop.Runtime/FileCareerRewardRecoveryStore.cs",
        "Chummer.Desktop.Runtime/FileSr6CareerAttributeRecoveryStore.cs",
        "Chummer.Desktop.Runtime/GrantBoundRoamingSyncLedger.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.Sr6CareerAttribute.cs",
        "Chummer.Presentation/IChummerClient.cs",
        "Chummer.Presentation/Overview/CareerRewardRecoverySurface.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.CareerRewardRecovery.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.CareerRewards.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.Sr6Recovery.cs",
        "Chummer.Presentation/Overview/ICharacterOverviewPresenter.cs",
        "Chummer.Presentation/Overview/Sr6CareerAttributeAdvanceSurface.cs",
        "Chummer.Tests/GrantBoundDesktopWorkspaceRoamingSyncTests.cs",
        "Chummer.Tests/Presentation/CareerAttributeAdvanceUiTests.cs",
        "Chummer.Tests/Presentation/CareerRewardRecoveryStoreTests.cs",
        "Chummer.Tests/Presentation/CharacterCreationWizardProjectorAuthorityFixtures.cs",
        "Chummer.Tests/Presentation/DesktopMouseFirstJourneyManualModeTests.cs",
        "Chummer.Tests/Presentation/Sr6CareerAttributeAdvanceFlowTests.cs",
        "Chummer.Tests/Presentation/Sr6CareerAttributeRecoveryStoreTests.cs",
        *OWNER_CONTEXT_SOURCE_FILES,
        "Chummer.Product.UnitTests/CreationWizardCoreProjectionTests.cs",
        "Chummer.CreationWizard.CoreProjection.Tests/CoreCreationProjectionScenario.cs",
        *(f"Chummer.CreationWizard.Presentation.Tests/{name}" for name in CREATION_WIZARD_TEST_FILES),
        "Chummer.CreationWizard.Presentation.Tests/Sr6BuildMethodSelectionTests.cs",
        "Chummer.Avalonia/App.WorkspaceOrigin.cs",
        "Chummer.Avalonia/App.axaml.cs",
        "Chummer.Avalonia/Chummer.Avalonia.csproj",
        "Chummer.Blazor/Chummer.Blazor.csproj",
        "Chummer.Blazor.Desktop/Chummer.Blazor.Desktop.csproj",
        "Chummer.Desktop.Runtime/DesktopUpdateManifest.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.Continuation.cs",
        "Chummer.Desktop.Runtime/Chummer.Desktop.Runtime.csproj",
        "Chummer.Presentation/AssemblyInfo.cs",
        "Chummer.Presentation/OriginBooks/OriginBookAuthoringSource.cs",
        "Chummer.Presentation/OriginBooks/OriginBookChapterText.cs",
        "Chummer.Presentation/OriginBooks/OriginBookProseDraft.cs",
        "Chummer.Presentation/OriginBooks/OriginStoryDecisionText.cs",
        "Chummer.Presentation/Chummer.Presentation.csproj",
        "Chummer.Presentation/IOwnerBoundWorkspaceContinuationClient.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.Continuation.cs",
        "Chummer.Presentation/Overview/IOwnerBoundWorkspaceContinuationPresenter.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.CreationBootstrap.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.Dialogs.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.cs",
        "Chummer.Presentation/Overview/CharacterCreationWizardProjector.cs",
        "Chummer.Presentation/Overview/CharacterOverviewState.cs",
        "Chummer.Presentation/Overview/DialogCoordinator.cs",
        "Chummer.Presentation/Overview/DesktopDialogFactory.cs",
        "Chummer.Presentation/Overview/IDialogCoordinator.cs",
        "Chummer.Presentation/Overview/IWorkspaceOverviewLifecycleCoordinator.cs",
        "Chummer.Presentation/Overview/IWorkspaceOverviewStateFactory.cs",
        "Chummer.Presentation/Overview/IWorkspaceOverviewPreparationFactory.cs",
        "Chummer.Presentation/Overview/WorkspaceOverviewLifecycleCoordinator.cs",
        "Chummer.Presentation/Overview/WorkspaceOverviewStateFactory.cs",
        "Chummer.Presentation/Overview/WorkspaceLinkedCharacterMutationPreview.cs",
        "Chummer.Product.UnitTests/Chummer.Product.UnitTests.csproj",
        "Chummer.Product.UnitTests/DesktopUpdateArtifactTests.cs",
        "Chummer.Tests/DesktopCrashRuntimeTests.cs",
        "Chummer.Tests/DesktopInstallLinkingRuntimeTests.cs",
        "Chummer.Tests/DesktopPreferenceRuntimeTests.cs",
        "Chummer.Tests/DesktopStartupSmokeRuntimeTests.cs",
        "Chummer.Tests/DesktopUpdateRuntimeTests.cs",
        "Chummer.Tests/InProcessWorkspaceContinuationTests.cs",
        "Chummer.Tests/Presentation/CareerActiveSkillAdvanceParityTests.cs",
        "Chummer.Tests/Presentation/CareerFreeSkillRatingTests.cs",
        "Chummer.Tests/Presentation/CareerAttributeAdvanceParityTests.cs",
        "Chummer.Tests/Presentation/CareerKnowledgeSkillAdvanceParityTests.cs",
        "Chummer.Tests/Presentation/CareerSkillGroupAdvanceParityTests.cs",
        "Chummer.Tests/Presentation/CareerSkillSpecializationParityTests.cs",
        "Chummer.Tests/Presentation/CareerWeaponFireParityTests.cs",
        "Chummer.Tests/Presentation/CharacterOverviewPresenterTests.cs",
        "Chummer.Desktop.Runtime/CareerGearPurchaseOwnerScope.cs",
        "Chummer.Desktop.Runtime/FileCareerGearPurchaseRecoveryStore.cs",
        "Chummer.Presentation/Overview/CareerGearPurchaseCoordinator.cs",
        "Chummer.Presentation/Overview/CareerGearPurchaseRecovery.cs",
        "Chummer.Tests/Presentation/CareerGearPurchaseRecoveryStoreTests.cs",
        "Chummer.Tests/Presentation/CareerGearPurchaseRestartVisibilityTests.cs",
        "Chummer.Tests/Presentation/GearCatalogAsyncLoadPresenterTests.cs",
        "Chummer.Avalonia/DesktopSr5LocalPlayService.cs",
        "Chummer.Avalonia/MainWindow.Sr5LocalPlay.cs",
        "Chummer.Desktop.Runtime.Tests/Sr6EqualControlStoreGateTests.cs",
        "Chummer.Desktop.Runtime/CountingSr6CareerAttributeRecoveryStore.cs",
        "Chummer.Tests/Presentation/CareerManualKarmaSr6OrdinaryRouteTests.cs",
        "Chummer.Tests/Presentation/DesktopFileCoordinatorFailureLegsTests.cs",
        "Chummer.Tests/Presentation/DesktopSr5LocalPlayTests.cs",
        "Chummer.Tests/Presentation/GearCatalogStreamingHygieneTests.cs",
        "Chummer.Tests/Presentation/GearQuoteGovernanceMatrixTests.cs",
        "Chummer.Tests/Presentation/GearQuoteGovernanceTests.cs",
        "Chummer.Tests/Presentation/Sr6LocalPlayAdmissionTests.cs",
        "Chummer.Tests/Presentation/Sr6RecoveryVerificationTests.cs",
        "Chummer.Tests/Presentation/WorkspacePrintPdfComposerTests.cs",
        "Chummer.Tests/Presentation/GearPurchaseDialogFeedSeamTests.cs",
        "Chummer.Tests/Presentation/CharacterCreationLifestylesOwnerTests.cs",
        "Chummer.Tests/Presentation/DesktopDialogFactoryTests.cs",
        "Chummer.Tests/Presentation/WorkspaceOverviewLoaderTests.cs",
        "Chummer.Tests/Presentation/WorkspaceXmlMutationCatalogTests.cs",
        "Chummer.Workspaces.Postgres/Chummer.Workspaces.Postgres.csproj",
        "Directory.Build.props",
        "Directory.Build.targets",
        "config/ui-owner-package-plane.lock.json",
        "global.json",
        "scripts/ai/verify.sh",
        "scripts/ai/with-package-plane.sh",
    }
)
CHILD_ENVIRONMENT_PASSTHROUGH = frozenset(
    {
        "ALL_PROXY",
        "HTTP_PROXY",
        "HTTPS_PROXY",
        "LANG",
        "LC_ALL",
        "NO_PROXY",
        "SSL_CERT_DIR",
        "SSL_CERT_FILE",
        "TZ",
        "all_proxy",
        "http_proxy",
        "https_proxy",
        "no_proxy",
    }
)


class VerificationError(ValueError):
    pass


def reject_duplicate_pairs(pairs: list[tuple[str, Any]]) -> dict[str, Any]:
    result: dict[str, Any] = {}
    for key, value in pairs:
        if key in result:
            raise VerificationError(f"duplicate JSON key: {key}")
        result[key] = value
    return result


def load_json(path: Path) -> dict[str, Any]:
    try:
        payload = json.loads(
            path.read_text(encoding="utf-8-sig"),
            object_pairs_hook=reject_duplicate_pairs,
            parse_constant=lambda value: (_ for _ in ()).throw(
                VerificationError(f"non-finite JSON number: {value}")
            ),
        )
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        raise VerificationError(f"could not read exact JSON {path}: {exc}") from exc
    if not isinstance(payload, dict):
        raise VerificationError(f"expected JSON object in {path}")
    return payload


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def source_digest(path: Path) -> str:
    """Hash tracked text with Git-portable LF normalization."""
    content = path.read_bytes()
    if b"\0" in content:
        raise VerificationError(f"locked consumer source is unexpectedly binary: {path}")
    return hashlib.sha256(content.replace(b"\r\n", b"\n")).hexdigest()


def exact_product_test_assembly_inventory(
    consumer: Path,
    assembly_path: Path,
    *,
    expected: dict[str, Any] | None = None,
    label: str = "product test assembly",
) -> dict[str, Any]:
    try:
        relative_path = assembly_path.relative_to(consumer).as_posix()
    except ValueError as exc:
        raise VerificationError("product test assembly is outside the consumer") from exc
    if relative_path != PRODUCT_TEST_ASSEMBLY:
        raise VerificationError("product test assembly path differs from authority")
    inventory = secure_regular_file_inventory(
        assembly_path,
        label=label,
        receipt_path=PRODUCT_TEST_ASSEMBLY,
    )
    if expected is not None and inventory != expected:
        raise VerificationError("product test assembly identity changed")
    return inventory


def require_relative(value: Any, label: str) -> str:
    if not isinstance(value, str) or not value:
        raise VerificationError(f"{label} is missing")
    pure = PurePosixPath(value)
    if pure.is_absolute() or ".." in pure.parts or "" in pure.parts:
        raise VerificationError(f"{label} must be a portable relative path")
    return pure.as_posix()


def require_windows_release_authority(
    release_version: str | None,
    release_channel: str | None,
) -> tuple[str, str]:
    if not isinstance(release_version, str) or not PORTABLE_RE.fullmatch(release_version):
        raise VerificationError("Windows release version must be one exact portable value")
    if release_version.lower() in WINDOWS_RELEASE_PLACEHOLDERS:
        raise VerificationError("Windows release version must not be a local placeholder")
    if release_channel != WINDOWS_RELEASE_CHANNEL:
        raise VerificationError(
            f"Windows release channel must be exactly {WINDOWS_RELEASE_CHANNEL}"
        )
    return release_version, release_channel


def run(
    command: list[str], *, cwd: Path, environment: dict[str, str], capture: bool = False
) -> subprocess.CompletedProcess[str]:
    completed = subprocess.run(
        command,
        cwd=cwd,
        env=environment,
        text=True,
        stdout=subprocess.PIPE if capture else None,
        stderr=subprocess.PIPE if capture else None,
        check=False,
    )
    if completed.returncode != 0:
        detail = (completed.stderr or "").strip().splitlines()
        suffix = f": {detail[-1]}" if detail else ""
        raise VerificationError(f"command failed ({Path(command[0]).name}){suffix}")
    return completed


def validate_lock(
    lock: dict[str, Any], *, allow_unsealed_ui_owner: bool = False
) -> None:
    expected_top_level = {
        "approvedPackageSources",
        "canonicalOwnerFeed",
        "consumer",
        "contractName",
        "contractVersion",
        "coreRuntimeFeed",
        "currentOwnerContractFeed",
        "externalPackages",
        "owners",
        "packages",
        "sdkArchive",
        "sdkVersion",
        "uiOwnerFeed",
    }
    legacy_unsealed = (
        allow_unsealed_ui_owner
        and lock.get("contractVersion") == 10
        and "uiOwnerFeed" not in lock
    )
    if set(lock) != expected_top_level - ({"uiOwnerFeed"} if legacy_unsealed else set()):
        raise VerificationError("package-plane lock has missing or extra top-level fields")
    if lock.get("contractName") != CONTRACT or lock.get("contractVersion") != (
        10 if legacy_unsealed else 11
    ):
        raise VerificationError("package-plane lock contract is invalid")
    if lock.get("approvedPackageSources") != ["same-run-local-feed"]:
        raise VerificationError("package-plane lock permits an unapproved feed")
    canonical_owner_feed = lock.get("canonicalOwnerFeed")
    if not isinstance(canonical_owner_feed, dict):
        raise VerificationError("Hub canonical package authority is missing")
    canonical_producer_commit = canonical_owner_feed.get("producerCommit")
    if not isinstance(canonical_producer_commit, str) or not COMMIT_RE.fullmatch(
        canonical_producer_commit
    ):
        raise VerificationError("Hub canonical producer commit is not exact")
    if canonical_owner_feed != EXPECTED_HUB_CANONICAL_FEED:
        raise VerificationError("Hub canonical package authority differs from the fixed feed")
    core_runtime_feed = lock.get("coreRuntimeFeed")
    if not isinstance(core_runtime_feed, dict) or set(core_runtime_feed) != {
        *EXPECTED_CORE_RUNTIME_FEED_METADATA,
        "packages",
    }:
        raise VerificationError("Core runtime package authority fields are not exact")
    core_runtime_metadata = {
        key: value for key, value in core_runtime_feed.items() if key != "packages"
    }
    if core_runtime_metadata != EXPECTED_CORE_RUNTIME_FEED_METADATA:
        raise VerificationError("Core runtime package authority differs from the fixed feed")
    core_runtime_packages = core_runtime_feed.get("packages")
    if (
        not isinstance(core_runtime_packages, list)
        or tuple(
            row.get("packageId") for row in core_runtime_packages if isinstance(row, dict)
        )
        != tuple(EXPECTED_CORE_RUNTIME_PACKAGES)
    ):
        raise VerificationError("Core runtime package set or order is not exact")
    core_runtime_names: set[str] = set()
    for package in core_runtime_packages:
        if not isinstance(package, dict) or set(package) != {
            "commit",
            "fileName",
            "packageId",
            "project",
            "repository",
            "sha256",
            "sizeBytes",
            "version",
        }:
            raise VerificationError("Core runtime package row is invalid")
        package_id = str(package["packageId"])
        expected = EXPECTED_CORE_RUNTIME_PACKAGES.get(package_id)
        file_name = require_relative(package["fileName"], "Core runtime package file name")
        project = require_relative(package["project"], "Core runtime package project")
        if "/" in file_name or file_name in core_runtime_names:
            raise VerificationError("Core runtime package file name is invalid or duplicated")
        core_runtime_names.add(file_name)
        if expected != (
            project,
            file_name,
            package["sha256"],
            package["sizeBytes"],
        ):
            raise VerificationError("Core runtime package bytes differ from the fixed feed")
        if (
            package["commit"] != CORE_RUNTIME_SOURCE_COMMIT
            or package["repository"] != EXPECTED_CORE_RUNTIME_FEED_METADATA["repository"]
            or package["version"] != CORE_RUNTIME_PACKAGE_VERSION
        ):
            raise VerificationError("Core runtime package source authority is not exact")
    current_owner_contract_feed = lock.get("currentOwnerContractFeed")
    if not isinstance(current_owner_contract_feed, dict):
        raise VerificationError("current owner-contract feed authority is missing")
    if current_owner_contract_feed.get("selectedForCoreRuntimeCompatibility") is not True:
        raise VerificationError(
            "current owner-contract feed is not selected for exact Core compatibility"
        )
    current_authority_sha256 = hashlib.sha256(
        json.dumps(
            current_owner_contract_feed,
            sort_keys=True,
            separators=(",", ":"),
        ).encode("utf-8")
    ).hexdigest()
    if current_authority_sha256 != EXPECTED_CURRENT_OWNER_CONTRACT_FEED_SHA256:
        raise VerificationError(
            "current owner-contract package authority differs from the fixed feed"
        )
    current_packages = current_owner_contract_feed.get("packages")
    if (
        not isinstance(current_packages, list)
        or {row.get("packageId") for row in current_packages if isinstance(row, dict)}
        != EXPECTED_CURRENT_OWNER_CONTRACT_PACKAGE_IDS
    ):
        raise VerificationError("current owner-contract package set is not exact")
    current_feed_rows = sorted(
        (
            {
                "fileName": row["fileName"],
                "sha256": row["sha256"],
                "sizeBytes": row["sizeBytes"],
            }
            for row in current_packages
        ),
        key=lambda row: row["fileName"],
    )
    current_feed_sha256 = hashlib.sha256(
        json.dumps(current_feed_rows, sort_keys=True, separators=(",", ":")).encode(
            "utf-8"
        )
    ).hexdigest()
    if current_feed_sha256 != current_owner_contract_feed.get(
        "packageFeedInventorySha256"
    ):
        raise VerificationError(
            "current owner-contract package inventory digest is inconsistent"
        )
    sdk = lock.get("sdkVersion")
    if sdk != EXPECTED_SDK_VERSION or lock.get("sdkArchive") != EXPECTED_SDK_ARCHIVE:
        raise VerificationError("package-plane SDK version differs from the fixed authority")
    external_packages = lock.get("externalPackages")
    owners = lock.get("owners")
    packages = lock.get("packages")
    if (
        not isinstance(external_packages, list)
        or len(external_packages) != EXPECTED_EXTERNAL_PACKAGE_COUNT
        or not isinstance(owners, list)
        or len(owners) != len(EXPECTED_OWNERS)
        or not isinstance(packages, list)
        or len(packages) != len(EXPECTED_PACKAGES)
    ):
        raise VerificationError("package-plane lock owner/package cardinality differs")
    external_names: set[str] = set()
    external_ids: set[str] = set()
    for package in external_packages:
        if not isinstance(package, dict) or set(package) != {
            "fileName",
            "packageId",
            "sha256",
            "source",
            "version",
        }:
            raise VerificationError("external package lock row is invalid")
        file_name = require_relative(package["fileName"], "external package file name")
        package_id = str(package["packageId"])
        version = str(package["version"])
        if "/" in file_name or not file_name.endswith(".nupkg") or file_name in external_names:
            raise VerificationError("external package file name is invalid or duplicated")
        if not PORTABLE_RE.fullmatch(package_id) or package_id in external_ids:
            raise VerificationError("external package ID is invalid or duplicated")
        if not PORTABLE_RE.fullmatch(version):
            raise VerificationError("external package version is invalid")
        expected_source = (
            "https://api.nuget.org/v3-flatcontainer/"
            f"{package_id.lower()}/{version.lower()}/{file_name.lower()}"
        )
        if package["source"] != expected_source:
            raise VerificationError("external package source is not its immutable NuGet path")
        if not isinstance(package["sha256"], str) or not SHA256_RE.fullmatch(package["sha256"]):
            raise VerificationError("external package SHA-256 is invalid")
        external_names.add(file_name)
        external_ids.add(package_id)
    external_authority_sha256 = hashlib.sha256(
        json.dumps(external_packages, sort_keys=True, separators=(",", ":")).encode("utf-8")
    ).hexdigest()
    historical = external_authority_sha256 == PREVIOUS_EXTERNAL_AUTHORITY_SHA256
    if not historical and external_authority_sha256 != EXPECTED_EXTERNAL_AUTHORITY_SHA256:
        raise VerificationError("external package authority differs from the fixed package/source set")
    external_by_name = {row["fileName"]: row for row in external_packages}
    for expected in EXPECTED_WINDOWS_RUNTIME_PACKAGES:
        locked = external_by_name.get(expected["fileName"])
        if locked != {key: value for key, value in expected.items() if key != "sizeBytes"}:
            raise VerificationError("Windows runtime package authority differs from the fixed closure")
    producer_directory = require_relative(
        canonical_owner_feed["producerDirectory"], "Hub canonical producer directory"
    )
    if "/" in producer_directory:
        raise VerificationError("Hub canonical producer directory must be single-level")
    owner_names: set[str] = set()
    for owner in owners:
        if not isinstance(owner, dict) or set(owner) != {"commit", "directory", "repository"}:
            raise VerificationError("package owner lock row is invalid")
        directory = require_relative(owner["directory"], "owner directory")
        if "/" in directory or directory in owner_names:
            raise VerificationError("owner directory must be unique and single-level")
        owner_names.add(directory)
        if not COMMIT_RE.fullmatch(str(owner["commit"])):
            raise VerificationError("owner commit is not exact")
        if EXPECTED_OWNERS.get(directory) != (owner["repository"], owner["commit"]):
            raise VerificationError("owner repository/commit differs from the fixed authority")
    ui_owner_feed = lock.get("uiOwnerFeed")
    if not legacy_unsealed:
        if not isinstance(ui_owner_feed, dict) or set(ui_owner_feed) != {
            "dependencyAuthorityCacheKey",
            "inventoryContract",
            "inventoryFileName",
            "inventorySha256",
            "packageRecipeCommit",
            "packageRecipeSha256",
            "packages",
            "producerLockFileName",
            "producerLockPath",
            "producerLockSha256",
            "receiptContract",
            "receiptFileName",
            "receiptSha256",
            "sdkVersion",
        }:
            raise VerificationError("UI-owner feed authority fields are not exact")
        if (
            ui_owner_feed["dependencyAuthorityCacheKey"]
            != upstream_owner_package_cache_manifest(lock)["cacheKey"]
            or ui_owner_feed["inventoryContract"]
            != UI_OWNER_FEED_INVENTORY_CONTRACT
            or ui_owner_feed["inventoryFileName"]
            != "ui-owner-packages.inventory.json"
            or ui_owner_feed["producerLockFileName"]
            != "ui-owner-package-plane.lock.json"
            or ui_owner_feed["producerLockPath"] != UI_OWNER_PRODUCER_LOCK_PATH
            or ui_owner_feed["receiptContract"] != UI_OWNER_FEED_RECEIPT_CONTRACT
            or ui_owner_feed["receiptFileName"] != "ui-owner-packages.receipt.json"
            or ui_owner_feed["sdkVersion"] != EXPECTED_SDK_VERSION
            or not COMMIT_RE.fullmatch(str(ui_owner_feed["packageRecipeCommit"]))
            or any(
                not SHA256_RE.fullmatch(str(ui_owner_feed[field]))
                for field in (
                    "inventorySha256",
                    "packageRecipeSha256",
                    "producerLockSha256",
                    "receiptSha256",
                )
            )
        ):
            raise VerificationError("UI-owner feed authority differs")
        if ui_owner_feed["packages"] != packages:
            raise VerificationError("UI-owner package rows differ from consumer lock")
    package_names: set[str] = set()
    package_ids: set[str] = set()
    for package in packages:
        package_fields = {
            "fileName",
            "ownerDirectory",
            "packageId",
            "project",
            "version",
        }
        if not legacy_unsealed:
            package_fields |= {
            "commit",
            "projectSha256",
            "repository",
            "sha256",
            "sizeBytes",
            "sourceTree",
            }
        if not isinstance(package, dict) or set(package) != package_fields:
            raise VerificationError("package lock row is invalid")
        if package["ownerDirectory"] not in owner_names | {producer_directory}:
            raise VerificationError("package owner directory is not locked")
        require_relative(package["project"], "package project")
        file_name = require_relative(package["fileName"], "package file name")
        if "/" in file_name or not file_name.endswith(".nupkg") or file_name in package_names:
            raise VerificationError("package file name is invalid or duplicated")
        if not PORTABLE_RE.fullmatch(str(package["packageId"])) or package["packageId"] in package_ids:
            raise VerificationError("package ID is invalid or duplicated")
        if not PORTABLE_RE.fullmatch(str(package["version"])):
            raise VerificationError("package version is invalid")
        if EXPECTED_PACKAGES.get(str(package["packageId"])) != (
            package["ownerDirectory"],
            package["project"],
            file_name,
            package["version"],
        ):
            raise VerificationError("owner package authority differs from the fixed package set")
        if not legacy_unsealed:
            source = EXPECTED_UI_OWNER_SOURCES.get(str(package["packageId"]))
            if source is None or any(
                package[field] != source[field]
                for field in (
                    "commit",
                    "ownerDirectory",
                    "project",
                    "projectSha256",
                    "repository",
                    "sourceTree",
                )
            ):
                raise VerificationError("owner package source authority differs")
            if (
                not SHA256_RE.fullmatch(str(package["sha256"]))
                or not isinstance(package["sizeBytes"], int)
                or package["sizeBytes"] <= 0
            ):
                raise VerificationError("owner package byte authority is invalid")
        package_names.add(file_name)
        package_ids.add(package["packageId"])
    core_runtime_ids = {row["packageId"] for row in core_runtime_packages}
    if core_runtime_ids != set(EXPECTED_CORE_RUNTIME_PACKAGES):
        raise VerificationError("package-plane lock omits a required Core runtime package")
    canonical_ids = {
        row["packageId"] for row in canonical_owner_feed["packages"]
    }
    canonical_names = {
        row["fileName"] for row in canonical_owner_feed["packages"]
    }
    if canonical_ids != HUB_CANONICAL_PACKAGE_IDS:
        raise VerificationError("Hub canonical package set is not exact")
    if (
        package_ids & canonical_ids
        or package_ids & core_runtime_ids
        or canonical_ids & core_runtime_ids
        or package_names & canonical_names
        or package_names & core_runtime_names
        or canonical_names & core_runtime_names
    ):
        raise VerificationError("Core, Hub, and UI package authorities overlap")
    if (
        package_ids & external_ids
        or package_names & external_names
        or canonical_ids & external_ids
        or canonical_names & external_names
        or core_runtime_ids & external_ids
        or core_runtime_names & external_names
    ):
        raise VerificationError("internal and external package authorities overlap")
    consumer = lock.get("consumer")
    if not isinstance(consumer, dict) or set(consumer) != {
        "buildProjects",
        "sourceFiles",
        "testProjects",
    }:
        raise VerificationError("consumer lock is invalid")
    build_projects = consumer["buildProjects"]
    if not isinstance(build_projects, list) or tuple(build_projects) != EXPECTED_BUILD_PROJECTS:
        raise VerificationError("consumer build project set differs from the fixed authority")
    for project in build_projects:
        require_relative(project, "consumer build project")
    test_projects = consumer["testProjects"]
    if not isinstance(test_projects, list) or tuple(test_projects) != EXPECTED_TEST_PROJECTS:
        raise VerificationError("consumer test project set differs from the fixed authority")
    for project in test_projects:
        require_relative(project, "consumer test project")
    source_files = consumer["sourceFiles"]
    expected_source_files = EXPECTED_CONSUMER_SOURCE_FILES - (
        {UI_OWNER_PRODUCER_LOCK_PATH} if legacy_unsealed else set()
    )
    if not isinstance(source_files, dict) or frozenset(source_files) != expected_source_files:
        raise VerificationError("consumer source-file set differs from the fixed authority")
    for name, digest in source_files.items():
        require_relative(name, "consumer source file")
        if not isinstance(digest, str) or not SHA256_RE.fullmatch(digest):
            raise VerificationError("consumer source-file digest is invalid")

    # Preserve verification of the sealed record. Its dependency set is
    # never sufficient for a replacement lock or an unsealed proposal.
    if historical and hashlib.sha256(encoded_json(lock)).hexdigest() != HISTORICAL_SEALED_LOCK_SHA256:
        raise VerificationError("external package authority is restricted to the historical sealed lock")


def load_split_preseal_verifier() -> Any:
    spec = importlib.util.spec_from_file_location(
        "chummer_ui_split_preseal_verifier", SPLIT_PRESEAL_VERIFIER_PATH
    )
    if spec is None or spec.loader is None:
        raise VerificationError("split-preseal verifier could not be loaded")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def fixed_next_authority_oracle_lock(repo_root: Path) -> dict[str, Any]:
    """Load the exact reviewed v10 lock embedded in this recipe."""

    oracle_path = repo_root / SEALED_NEXT_AUTHORITY_ORACLE_PATH
    raw = secure_regular_file_bytes(
        oracle_path, label="sealed-next authority oracle fixture"
    )
    canonical_oracle = SEALED_NEXT_AUTHORITY_ORACLE["canonicalLock"]
    if (
        len(raw) != canonical_oracle["rawSizeBytes"]
        or hashlib.sha256(raw).hexdigest() != canonical_oracle["rawSha256"]
    ):
        raise VerificationError("sealed-next authority oracle raw bytes differ")
    try:
        value = json.loads(raw)
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise VerificationError("sealed-next authority oracle is not JSON") from exc
    if not isinstance(value, dict):
        raise VerificationError("sealed-next authority oracle is not an object")
    canonical = encoded_json(value)
    if (
        len(canonical) != canonical_oracle["semanticCanonicalSizeBytes"]
        or hashlib.sha256(canonical).hexdigest()
        != canonical_oracle["semanticCanonicalSha256"]
    ):
        raise VerificationError(
            "sealed-next authority oracle canonical semantics differ"
        )
    producer_oracle = SEALED_NEXT_AUTHORITY_ORACLE["producerLock"]
    if (
        value.get("contractVersion") != LEGACY_UNSEALED_CONTRACT_VERSION
        or "uiOwnerFeed" in value
        or not producer_oracle["absentAtCommit"]
        or frozenset(value.get("consumer", {}).get("sourceFiles", {}))
        != EXPECTED_CONSUMER_SOURCE_FILES - {UI_OWNER_PRODUCER_LOCK_PATH}
        or producer_oracle["path"] in value.get("consumer", {}).get(
            "sourceFiles", {}
        )
    ):
        raise VerificationError(
            "sealed-next authority oracle is not the exact producer-absent v10 shape"
        )
    validate_lock(value, allow_unsealed_ui_owner=True)
    return value


def build_next_unsealed_authority_lock(
    repo_root: Path, previous_lock: dict[str, Any]
) -> dict[str, Any]:
    """Derive the exact next upstream authority without mutating sealed bytes."""

    next_lock = copy.deepcopy(previous_lock)
    # Bind the complete input before replacing any row. Otherwise a forged
    # package digest could be silently erased during the transition.
    external = next_lock.get("externalPackages")
    previous_digest = hashlib.sha256(
        json.dumps(external, sort_keys=True, separators=(",", ":")).encode("utf-8")
    ).hexdigest()
    if previous_digest == PREVIOUS_EXTERNAL_AUTHORITY_SHA256:
        # The previous external set only belongs to the exact historical seal.
        # Check before replacing the old Core feed and consumer entries below.
        if hashlib.sha256(encoded_json(previous_lock)).hexdigest() != HISTORICAL_SEALED_LOCK_SHA256:
            raise VerificationError("external package authority is restricted to the historical sealed lock")
        for package in external:
            package_id = package["packageId"]
            if package_id not in SERVICED_EXTENSIONS:
                continue
            version = "10.0.16"
            lower_id = package_id.lower()
            filename = f"{lower_id}.{version}.nupkg"
            package.update(
                fileName=filename,
                version=version,
                sha256=SERVICED_EXTENSIONS[package_id],
                source=f"https://api.nuget.org/v3-flatcontainer/{lower_id}/{version}/{filename}",
            )
    elif previous_digest != EXPECTED_EXTERNAL_AUTHORITY_SHA256:
        raise VerificationError("external package authority differs before servicing")
    next_lock["contractVersion"] = LEGACY_UNSEALED_CONTRACT_VERSION
    next_lock["canonicalOwnerFeed"] = copy.deepcopy(EXPECTED_HUB_CANONICAL_FEED)
    core_authority = copy.deepcopy(EXPECTED_CORE_RUNTIME_FEED_METADATA)
    core_version = core_authority["packageVersion"]
    core_commit = core_authority["runtimeSourceCommit"]
    core_repository = core_authority["repository"]
    core_authority["packages"] = [
        {
            "commit": core_commit,
            "fileName": file_name,
            "packageId": package_id,
            "project": project,
            "repository": core_repository,
            "sha256": sha256,
            "sizeBytes": size_bytes,
            "version": core_version,
        }
        for package_id, (project, file_name, sha256, size_bytes) in (
            EXPECTED_CORE_RUNTIME_PACKAGES.items()
        )
    ]
    next_lock["coreRuntimeFeed"] = core_authority
    next_lock["owners"] = [
        {
            "commit": commit,
            "directory": directory,
            "repository": repository,
        }
        for directory, (repository, commit) in EXPECTED_OWNERS.items()
    ]
    next_lock["packages"] = [
        {
            "fileName": file_name,
            "ownerDirectory": owner_directory,
            "packageId": package_id,
            "project": project,
            "version": version,
        }
        for package_id, (owner_directory, project, file_name, version) in (
            EXPECTED_PACKAGES.items()
        )
    ]
    next_lock.pop("uiOwnerFeed", None)
    source_names = EXPECTED_CONSUMER_SOURCE_FILES - {UI_OWNER_PRODUCER_LOCK_PATH}
    next_lock["consumer"]["sourceFiles"] = {
        relative: source_digest(repo_root / relative)
        for relative in sorted(source_names)
    }
    validate_lock(next_lock, allow_unsealed_ui_owner=True)
    oracle_lock = fixed_next_authority_oracle_lock(repo_root)
    if next_lock != oracle_lock:
        raise VerificationError(
            "sealed-next transition differs from the fixed authority oracle"
        )
    return copy.deepcopy(oracle_lock)


def build_proposed_sealed_authority_lock(
    unsealed_lock: dict[str, Any],
    *,
    ui_owner_authority: dict[str, Any],
    package_rows: list[dict[str, Any]],
    producer_lock_sha256: str,
) -> dict[str, Any]:
    validate_lock(unsealed_lock, allow_unsealed_ui_owner=True)
    if not SHA256_RE.fullmatch(producer_lock_sha256):
        raise VerificationError("proposed producer-lock digest is invalid")
    proposed_lock = copy.deepcopy(unsealed_lock)
    proposed_lock["contractVersion"] = 11
    proposed_lock["uiOwnerFeed"] = copy.deepcopy(ui_owner_authority)
    proposed_lock["packages"] = copy.deepcopy(package_rows)
    proposed_lock["consumer"]["sourceFiles"][
        UI_OWNER_PRODUCER_LOCK_PATH
    ] = producer_lock_sha256
    validate_lock(proposed_lock)
    return proposed_lock


def validate_sealed_next_transition(
    repo_root: Path,
    *,
    head: str,
    lock_inventory: dict[str, Any],
) -> dict[str, Any]:
    split_preseal = load_split_preseal_verifier()
    if split_preseal.NEXT_AUTHORITY_ORACLE != SEALED_NEXT_AUTHORITY_ORACLE:
        raise VerificationError("sealed-next transition oracle definitions differ")
    marker_path = repo_root / split_preseal.MARKER_PATH
    marker = split_preseal.load_marker_bytes(
        split_preseal.secure_worktree_bytes(marker_path)
    )
    marker_base = split_preseal.require_commit(
        str(marker.get("baseCommit", "")), "transition marker base"
    )
    try:
        preseal_receipt = split_preseal.validate_preseal(
            repo_root,
            base=marker_base,
            head=head,
        )
    except split_preseal.PresealError as exc:
        raise VerificationError(
            f"sealed-next transition preseal differs: {exc}"
        ) from exc
    locked_rows = {
        row["path"]: row for row in preseal_receipt["canonicalSealedLocks"]
    }
    if (
        set(locked_rows) != {CANONICAL_PACKAGE_PLANE_LOCK.as_posix(), UI_OWNER_PRODUCER_LOCK_PATH}
        or locked_rows[CANONICAL_PACKAGE_PLANE_LOCK.as_posix()]["sha256"]
        != lock_inventory["sha256"]
    ):
        raise VerificationError("sealed-next transition previous lock binding differs")
    if preseal_receipt.get("nextAuthorityOracle") != SEALED_NEXT_AUTHORITY_ORACLE:
        raise VerificationError("sealed-next transition marker oracle differs")
    return preseal_receipt


def validate_test_compile_items(root: Path) -> None:
    project = root / EXPECTED_TEST_PROJECTS[0]
    try:
        document = ET.parse(project).getroot()
    except (OSError, ET.ParseError) as exc:
        raise VerificationError("product unit-test project XML is unavailable or invalid") from exc
    default_compile = [
        (group, child)
        for group in document.findall("PropertyGroup")
        for child in group.findall("EnableDefaultCompileItems")
    ]
    if (
        len(default_compile) != 1
        or default_compile[0][0].attrib
        or default_compile[0][1].attrib
        or list(default_compile[0][1])
        or (default_compile[0][1].text or "").strip().casefold() != "false"
    ):
        raise VerificationError("product unit-test project must disable default compile globs")
    actual: dict[str, str | None] = {}
    for group in document.findall("ItemGroup"):
        compile_items = group.findall("Compile")
        if compile_items and group.attrib:
            raise VerificationError("product unit-test Compile ItemGroup must be unconditional")
        for item in compile_items:
            if set(item.attrib) - {"Include", "Link"} or list(item) or (item.text or "").strip():
                raise VerificationError("product unit-test Compile item is not exact")
            include = item.attrib.get("Include")
            if not include or include in actual:
                raise VerificationError("product unit-test Compile item is missing or duplicated")
            actual[include] = item.attrib.get("Link")
    if actual != EXPECTED_TEST_COMPILE_ITEMS:
        raise VerificationError("product unit-test compile source set differs from fixed authority")


def isolated_child_environment(
    caches: Path,
    parent: dict[str, str] | None = None,
    *,
    trusted_dotnet_root: Path,
) -> dict[str, str]:
    if caches.is_symlink() or (caches.exists() and not caches.is_dir()):
        raise VerificationError("isolated child cache root is not an exact directory")
    caches.mkdir(mode=0o700, parents=True, exist_ok=True)
    incoming = os.environ if parent is None else parent
    dotnet = trusted_dotnet_root / "dotnet"
    for command in (TRUSTED_BASH, TRUSTED_GIT, TRUSTED_PYTHON3, dotnet):
        try:
            metadata = command.lstat()
        except OSError as exc:
            raise VerificationError(f"trusted child executable is unavailable: {command}") from exc
        if command.is_symlink() or not stat.S_ISREG(metadata.st_mode) or not os.access(command, os.X_OK):
            raise VerificationError(f"trusted child executable is invalid: {command}")
    path_value = f"{trusted_dotnet_root}:{TRUSTED_SYSTEM_PATH}"
    environment = {
        key: value
        for key, value in incoming.items()
        if key in CHILD_ENVIRONMENT_PASSTHROUGH and value
    }
    bounded_directories = {
        "DOTNET_CLI_HOME": caches / "dotnet-home",
        "HOME": caches / "home",
        "NUGET_HTTP_CACHE_PATH": caches / "nuget-http",
        "NUGET_PACKAGES": caches / "owner-nuget",
        "NUGET_PLUGINS_CACHE_PATH": caches / "nuget-plugins",
        "TMP": caches / "tmp",
        "TEMP": caches / "tmp",
        "TMPDIR": caches / "tmp",
        "XDG_CACHE_HOME": caches / "xdg-cache",
        "XDG_CONFIG_HOME": caches / "xdg-config",
        "XDG_DATA_HOME": caches / "xdg-data",
    }
    for directory in set(bounded_directories.values()):
        directory.mkdir(mode=0o700)
    git_config = caches / "isolated.gitconfig"
    if git_config.exists() or git_config.is_symlink():
        raise VerificationError("isolated child Git configuration already exists")
    # Let the trusted Git/libcurl negotiate the transport. Pinning HTTP/1.1
    # broke anonymous public fetches on the local builder's network path.
    # This also applies to nested producers. No credential helper,
    # authentication material or ambient configuration is admitted.
    git_config.write_text(
        "[credential]\n\thelper =\n",
        encoding="utf-8",
    )
    environment.update(
        {
            **{key: str(value) for key, value in bounded_directories.items()},
            "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
            "DOTNET_MULTILEVEL_LOOKUP": "0",
            "DOTNET_NOLOGO": "1",
            "DOTNET_SKIP_FIRST_TIME_EXPERIENCE": "1",
            "GIT_CONFIG_GLOBAL": str(git_config),
            "GIT_CONFIG_NOSYSTEM": "1",
            "GIT_TERMINAL_PROMPT": "0",
            "MSBUILDDISABLENODEREUSE": "1",
            "NUGET_XMLDOC_MODE": "skip",
            "PATH": path_value,
        }
    )
    return environment


def verify_source_files(root: Path, locked: dict[str, str]) -> list[dict[str, Any]]:
    rows = []
    for relative, expected in sorted(locked.items()):
        path = root / relative
        try:
            metadata = path.lstat()
        except OSError as exc:
            raise VerificationError(f"locked consumer source is unavailable: {relative}") from exc
        if not stat.S_ISREG(metadata.st_mode) or path.is_symlink():
            raise VerificationError(f"locked consumer source is not a regular file: {relative}")
        actual = source_digest(path)
        if actual != expected:
            raise VerificationError(f"consumer source differs from package-plane lock: {relative}")
        rows.append({"path": relative, "sha256": actual, "sizeBytes": metadata.st_size})
    return rows


def package_inventory(
    feed: Path,
    expected_names: set[str],
    locked_sha256: dict[str, str] | None = None,
) -> list[dict[str, Any]]:
    actual_paths = sorted(feed.iterdir())
    for path in actual_paths:
        metadata = path.lstat()
        if path.is_symlink() or not stat.S_ISREG(metadata.st_mode):
            raise VerificationError("same-run feed contains a directory, link, or special entry")
    if {path.name for path in actual_paths} != expected_names:
        raise VerificationError("same-run feed contains missing or unexpected package bytes")
    rows = []
    for path in actual_paths:
        row = secure_regular_file_inventory(
            path,
            label="same-run package",
            receipt_path=path.name,
            validate_nuget=True,
        )
        digest = row["sha256"]
        if locked_sha256 is not None and path.name in locked_sha256:
            if digest != locked_sha256[path.name]:
                raise VerificationError(f"locked package changed: {path.name}")
        rows.append(
            {
                "fileName": path.name,
                "sha256": digest,
                "sizeBytes": row["sizeBytes"],
            }
        )
    return rows


def acquire_external_package(package: dict[str, str], feed: Path) -> None:
    target = feed / package["fileName"]
    if target.exists() or target.is_symlink():
        raise VerificationError(f"external package target already exists: {target.name}")
    request = urllib.request.Request(
        package["source"],
        headers={"User-Agent": "chummer6-ui-fresh-package-plane/2"},
    )
    digest = hashlib.sha256()
    size = 0
    with urllib.request.urlopen(request, timeout=30) as source, target.open("xb") as output:
        while chunk := source.read(1024 * 1024):
            size += len(chunk)
            if size > 96 * 1024 * 1024:
                raise VerificationError("external package exceeds the fixed 96 MiB limit")
            digest.update(chunk)
            output.write(chunk)
        output.flush()
        os.fsync(output.fileno())
    expected_size = EXPECTED_WINDOWS_RUNTIME_PACKAGE_SIZES.get(package["fileName"])
    if (
        size == 0
        or digest.hexdigest() != package["sha256"]
        or (expected_size is not None and size != expected_size)
    ):
        target.unlink(missing_ok=True)
        raise VerificationError(
            f"external package digest or fixed size differs: {package['fileName']}"
        )


def acquire_sdk(archive: dict[str, str], toolchain_root: Path) -> tuple[Path, str]:
    if toolchain_root.exists() or toolchain_root.is_symlink():
        raise VerificationError("private SDK root must be new")
    archive_path = toolchain_root.parent / archive["fileName"]
    if archive_path.exists() or archive_path.is_symlink():
        raise VerificationError("private SDK archive target already exists")
    request = urllib.request.Request(
        archive["source"],
        headers={"User-Agent": "chummer6-ui-fresh-package-plane/3"},
    )
    digest = hashlib.sha512()
    size = 0
    try:
        with urllib.request.urlopen(request, timeout=60) as source, archive_path.open("xb") as output:
            while chunk := source.read(1024 * 1024):
                size += len(chunk)
                if size > MAX_SDK_ARCHIVE_BYTES:
                    raise VerificationError("private SDK archive exceeds the fixed size bound")
                digest.update(chunk)
                output.write(chunk)
            output.flush()
            os.fsync(output.fileno())
    except BaseException:
        archive_path.unlink(missing_ok=True)
        raise
    archive_sha512 = digest.hexdigest()
    if size == 0 or archive_sha512 != archive["sha512"]:
        archive_path.unlink(missing_ok=True)
        raise VerificationError("private SDK archive digest differs")
    toolchain_root.mkdir(mode=0o700)
    try:
        with tarfile.open(archive_path, mode="r:gz") as bundle:
            bundle.extractall(toolchain_root, filter="data")
    except (OSError, tarfile.TarError) as exc:
        raise VerificationError("private SDK archive is not a safe tarball") from exc
    dotnet = toolchain_root / "dotnet"
    if dotnet.is_symlink() or not dotnet.is_file() or not os.access(dotnet, os.X_OK):
        raise VerificationError("private SDK archive has no exact dotnet host")
    return toolchain_root, archive_sha512


def require_exact_sdk(
    cwd: Path, environment: dict[str, str], expected: str, label: str
) -> str:
    actual = run(
        ["dotnet", "--version"],
        cwd=cwd,
        environment=environment,
        capture=True,
    ).stdout.strip()
    if actual != expected:
        raise VerificationError(f"{label} SDK differs from lock: {actual}")
    return actual


def require_inventory_unchanged(
    before: list[dict[str, Any]], after: list[dict[str, Any]]
) -> None:
    if before != after:
        raise VerificationError("same-run package feed changed during restore/build")


def inventory_sha256(rows: list[dict[str, Any]]) -> str:
    encoded = json.dumps(rows, sort_keys=True, separators=(",", ":")).encode("utf-8")
    return hashlib.sha256(encoded).hexdigest()


def _stable_file_identity(metadata: os.stat_result) -> tuple[int, ...]:
    return (
        metadata.st_dev,
        metadata.st_ino,
        metadata.st_mode,
        metadata.st_nlink,
        metadata.st_size,
        metadata.st_mtime_ns,
        metadata.st_ctime_ns,
    )


def secure_regular_file_inventory(
    path: Path,
    *,
    label: str,
    receipt_path: str | None = None,
    validate_nuget: bool = False,
) -> dict[str, Any]:
    try:
        path_metadata = path.lstat()
        # O_BINARY is REQUIRED on Windows: text-mode opens silently translate
        # CRLF to LF (and truncate binary reads at 0x1A), corrupting byte
        # custody. No-op on POSIX. Defect class seen 2026-11-02 and 2026-11-10.
        descriptor = os.open(
            path,
            os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0) | getattr(os, "O_BINARY", 0),
        )
    except OSError as exc:
        raise VerificationError(f"{label} is unavailable: {path}") from exc
    try:
        opened_metadata = os.fstat(descriptor)
        if (
            path.is_symlink()
            or not stat.S_ISREG(path_metadata.st_mode)
            or not stat.S_ISREG(opened_metadata.st_mode)
            or path_metadata.st_nlink != 1
            or opened_metadata.st_nlink != 1
            or _stable_file_identity(path_metadata)
            != _stable_file_identity(opened_metadata)
        ):
            raise VerificationError(
                f"{label} must be one stable regular non-linked file: {path}"
            )
        if validate_nuget:
            try:
                with os.fdopen(os.dup(descriptor), "rb") as package_stream:
                    with ZipFile(package_stream) as package:
                        names = package.namelist()
                        if (
                            not names
                            or len(names) != len(set(names))
                            or not any(name.endswith(".nuspec") for name in names)
                        ):
                            raise VerificationError(
                                f"package ZIP inventory is invalid: {path.name}"
                            )
            except BadZipFile as exc:
                raise VerificationError(
                    f"package is not a valid NuGet ZIP: {path.name}"
                ) from exc
        os.lseek(descriptor, 0, os.SEEK_SET)
        digest = hashlib.sha256()
        while chunk := os.read(descriptor, 1024 * 1024):
            digest.update(chunk)
        after_metadata = os.fstat(descriptor)
        final_path_metadata = path.lstat()
        if (
            _stable_file_identity(opened_metadata)
            != _stable_file_identity(after_metadata)
            or _stable_file_identity(opened_metadata)
            != _stable_file_identity(final_path_metadata)
        ):
            raise VerificationError(f"{label} changed while it was inventoried: {path}")
        return {
            "path": receipt_path if receipt_path is not None else str(path),
            "sha256": digest.hexdigest(),
            "sizeBytes": opened_metadata.st_size,
        }
    finally:
        os.close(descriptor)


def exact_file_inventory(path: Path) -> dict[str, Any]:
    return secure_regular_file_inventory(path, label="exact file")


def secure_regular_file_bytes(path: Path, *, label: str) -> bytes:
    before = secure_regular_file_inventory(path, label=label)
    metadata = path.lstat()
    descriptor = os.open(path, os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0))
    try:
        opened_metadata = os.fstat(descriptor)
        if _stable_file_identity(metadata) != _stable_file_identity(opened_metadata):
            raise VerificationError(f"{label} changed before exact-byte read")
        chunks: list[bytes] = []
        while chunk := os.read(descriptor, 1024 * 1024):
            chunks.append(chunk)
        if _stable_file_identity(opened_metadata) != _stable_file_identity(
            os.fstat(descriptor)
        ):
            raise VerificationError(f"{label} changed during exact-byte read")
    finally:
        os.close(descriptor)
    content = b"".join(chunks)
    after = secure_regular_file_inventory(path, label=label)
    if before != after or hashlib.sha256(content).hexdigest() != before["sha256"]:
        raise VerificationError(f"{label} exact bytes differ from its inventory")
    return content


def raise_tree_walk_error(error: OSError) -> None:
    raise VerificationError(f"publish asset tree traversal failed: {error}") from error


def require_owned_traversable_directory(path: Path, label: str) -> os.stat_result:
    try:
        metadata = path.lstat()
    except OSError as exc:
        raise VerificationError(f"{label} is unavailable: {path}") from exc
    if (
        path.is_symlink()
        or not stat.S_ISDIR(metadata.st_mode)
        or metadata.st_uid != os.geteuid()
        or stat.S_IMODE(metadata.st_mode) & 0o500 != 0o500
    ):
        raise VerificationError(
            f"{label} must be an euid-owned readable/traversable directory: {path}"
        )
    return metadata


def directory_asset_inventory(root: Path) -> list[dict[str, Any]]:
    require_owned_traversable_directory(root, "asset inventory root")
    rows: list[dict[str, Any]] = []
    for directory, directory_names, file_names in os.walk(
        root,
        followlinks=False,
        onerror=raise_tree_walk_error,
    ):
        directory_path = Path(directory)
        require_owned_traversable_directory(
            directory_path,
            "publish asset directory",
        )
        directory_names.sort()
        file_names.sort()
        if directory_path != root and not directory_names and not file_names:
            raise VerificationError("publish assets contain an unbound empty directory")
        for name in directory_names:
            path = directory_path / name
            require_owned_traversable_directory(path, "publish asset directory")
        for name in file_names:
            path = directory_path / name
            relative = path.relative_to(root).as_posix()
            require_relative(relative, "publish asset path")
            rows.append(
                secure_regular_file_inventory(
                    path,
                    label="publish asset",
                    receipt_path=relative,
                )
            )
    return sorted(rows, key=lambda row: row["path"])


def validate_windows_asset_inventory(rows: list[dict[str, Any]]) -> None:
    invalid_characters = frozenset('<>:"\\|?*')
    reserved = {
        "CON",
        "PRN",
        "AUX",
        "NUL",
        *(f"COM{number}" for number in range(1, 10)),
        *(f"LPT{number}" for number in range(1, 10)),
    }
    folded_paths: set[str] = set()
    for row in rows:
        relative = require_relative(row.get("path"), "Windows publish asset path")
        pure = PurePosixPath(relative)
        for component in pure.parts:
            if (
                component.endswith((" ", "."))
                or any(character in invalid_characters or ord(character) < 32 for character in component)
                or component.split(".", 1)[0].upper() in reserved
            ):
                raise VerificationError(
                    f"publish asset path is invalid on Windows: {relative}"
                )
        folded = relative.casefold()
        if folded in folded_paths:
            raise VerificationError("publish asset paths collide under Windows case-folding")
        folded_paths.add(folded)


def validate_retained_bundle_target(target: Path) -> tuple[Path, int]:
    if not target.is_absolute() or not target.name:
        raise VerificationError("retained bundle output must be an absolute directory path")
    parent = target.parent
    try:
        parent_metadata = parent.lstat()
        physical_parent = parent.resolve(strict=True)
    except OSError as exc:
        raise VerificationError("retained bundle parent must already exist") from exc
    if (
        parent.is_symlink()
        or not stat.S_ISDIR(parent_metadata.st_mode)
        or physical_parent != parent
        or parent_metadata.st_uid != os.geteuid()
        or stat.S_IMODE(parent_metadata.st_mode) & 0o022
    ):
        raise VerificationError(
            "retained bundle parent must be physical, euid-owned, and not group/world-writable"
        )
    try:
        target.lstat()
    except FileNotFoundError:
        pass
    except OSError as exc:
        raise VerificationError("retained bundle target could not be inspected") from exc
    else:
        raise VerificationError("retained bundle target must be absent")
    return parent, parent_metadata.st_dev


def validate_owner_cache_transaction_paths(
    repo_root: Path,
    output: Path,
    receipt_output: Path,
) -> None:
    if not receipt_output.is_absolute():
        raise VerificationError("receipt output must be an absolute path")
    try:
        output.relative_to(repo_root)
    except ValueError:
        pass
    else:
        raise VerificationError(
            "owner-package cache output must be outside the consumer checkout"
        )
    normalized_receipt = Path(os.path.abspath(receipt_output))
    if normalized_receipt == output or output in normalized_receipt.parents:
        raise VerificationError(
            "receipt output must be outside the retained owner-package cache"
        )


def require_same_filesystem(parent_device: int, staging: Path) -> os.stat_result:
    metadata = staging.lstat()
    if staging.is_symlink() or not stat.S_ISDIR(metadata.st_mode):
        raise VerificationError("retained bundle staging is not a physical directory")
    if metadata.st_uid != os.geteuid() or stat.S_IMODE(metadata.st_mode) != 0o700:
        raise VerificationError("retained bundle staging must be euid-owned mode 0700")
    if metadata.st_dev != parent_device:
        raise VerificationError("retained bundle staging and target are cross-filesystem")
    return metadata


def fsync_directory(path: Path) -> None:
    flags = os.O_RDONLY | getattr(os, "O_DIRECTORY", 0) | getattr(os, "O_NOFOLLOW", 0)
    descriptor = os.open(path, flags)
    try:
        os.fsync(descriptor)
    finally:
        os.close(descriptor)


def fsync_asset_tree(root: Path) -> None:
    directories: list[Path] = []
    require_owned_traversable_directory(root, "fsync asset root")
    for directory, directory_names, file_names in os.walk(
        root,
        followlinks=False,
        onerror=raise_tree_walk_error,
    ):
        directory_path = Path(directory)
        require_owned_traversable_directory(directory_path, "fsync asset directory")
        directories.append(directory_path)
        for name in sorted(directory_names):
            path = directory_path / name
            require_owned_traversable_directory(path, "fsync asset directory")
        for name in sorted(file_names):
            path = directory_path / name
            metadata = path.lstat()
            if (
                path.is_symlink()
                or not stat.S_ISREG(metadata.st_mode)
                or metadata.st_nlink != 1
            ):
                raise VerificationError("publish assets changed before retention")
            descriptor = os.open(
                path,
                os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0),
            )
            try:
                opened_metadata = os.fstat(descriptor)
                if _stable_file_identity(metadata) != _stable_file_identity(opened_metadata):
                    raise VerificationError("publish assets changed before retention")
                os.fsync(descriptor)
                if _stable_file_identity(opened_metadata) != _stable_file_identity(
                    os.fstat(descriptor)
                ):
                    raise VerificationError("publish assets changed during fsync")
            finally:
                os.close(descriptor)
    for directory in sorted(directories, key=lambda path: len(path.parts), reverse=True):
        fsync_directory(directory)


def remove_owned_staging_tree(root: Path, identity: tuple[int, int]) -> None:
    metadata = root.lstat()
    if (
        root.is_symlink()
        or not stat.S_ISDIR(metadata.st_mode)
        or metadata.st_uid != os.geteuid()
        or (metadata.st_dev, metadata.st_ino) != tuple(identity)
    ):
        raise VerificationError("owned staging identity changed before cleanup")

    def repair_owned_tree(path: Path) -> None:
        candidate = path.lstat()
        if path.is_symlink() or not stat.S_ISDIR(candidate.st_mode):
            raise VerificationError("owned staging directory changed during cleanup")
        if candidate.st_uid != os.geteuid():
            raise VerificationError("owned staging directory owner changed during cleanup")
        path.chmod(0o700)
        try:
            entries = list(os.scandir(path))
        except OSError as exc:
            raise VerificationError("owned staging could not be traversed for cleanup") from exc
        for entry in entries:
            child = path / entry.name
            child_metadata = child.lstat()
            if child_metadata.st_uid != os.geteuid():
                raise VerificationError("owned staging entry owner changed during cleanup")
            if child.is_symlink():
                continue
            if stat.S_ISDIR(child_metadata.st_mode):
                repair_owned_tree(child)

    repair_owned_tree(root)
    shutil.rmtree(root)
    if root.exists() or root.is_symlink():
        raise VerificationError("owned staging cleanup was incomplete")


def atomic_rename_noreplace(source: Path, target: Path) -> None:
    if os.name != "posix":
        raise VerificationError("atomic no-replace retention requires POSIX renameat2")
    libc = ctypes.CDLL(None, use_errno=True)
    renameat2 = getattr(libc, "renameat2", None)
    if renameat2 is None:
        raise VerificationError("atomic no-replace retention is unavailable")
    renameat2.argtypes = [ctypes.c_int, ctypes.c_char_p, ctypes.c_int, ctypes.c_char_p, ctypes.c_uint]
    renameat2.restype = ctypes.c_int
    at_fdcwd = -100
    rename_noreplace = 1
    result = renameat2(
        at_fdcwd,
        os.fsencode(source),
        at_fdcwd,
        os.fsencode(target),
        rename_noreplace,
    )
    if result == 0:
        return
    error_number = ctypes.get_errno()
    if error_number == errno.EEXIST:
        raise VerificationError("retained bundle target appeared before atomic rename")
    if error_number == errno.EXDEV:
        raise VerificationError("retained bundle atomic rename was cross-filesystem")
    raise VerificationError(
        f"retained bundle atomic no-replace rename failed: {os.strerror(error_number)}"
    )


def validate_transition_lock_output_targets(
    args: argparse.Namespace,
    *,
    repo_root: Path,
    owner_cache_output: Path,
) -> tuple[Path, Path, Path, int] | None:
    """Validate the exact external two-file output transaction before production."""

    requested = bool(getattr(args, "transition_from_sealed_preseal", False))
    canonical = getattr(args, "proposed_package_plane_lock_output", None)
    producer = getattr(args, "proposed_ui_owner_lock_output", None)
    supplied = canonical is not None or producer is not None
    if not requested:
        if supplied:
            raise VerificationError(
                "proposed lock outputs require sealed-next authority transition"
            )
        return None
    if canonical is None or producer is None:
        raise VerificationError(
            "sealed-next authority transition requires both proposed lock outputs"
        )
    targets = (canonical, producer)
    expected_names = (
        CANONICAL_PACKAGE_PLANE_LOCK.name,
        Path(UI_OWNER_PRODUCER_LOCK_PATH).name,
    )
    if tuple(path.name for path in targets) != expected_names:
        raise VerificationError(
            "proposed lock outputs must use the two canonical lock filenames"
        )
    if canonical == producer:
        raise VerificationError("proposed lock output paths must be distinct")
    receipt_output = args.receipt_output
    transaction_paths = (
        canonical,
        producer,
        owner_cache_output,
        receipt_output,
    )
    if any(
        not path.is_absolute() or Path(os.path.abspath(path)) != path
        for path in transaction_paths
    ):
        raise VerificationError(
            "transition cache, receipt, and proposed outputs must be normalized absolute paths"
        )
    for path in transaction_paths:
        try:
            path.relative_to(repo_root)
        except ValueError:
            pass
        else:
            raise VerificationError(
                "transition cache, receipt, and proposed outputs must be outside the consumer checkout"
            )
    for index, left in enumerate(transaction_paths):
        for right in transaction_paths[index + 1 :]:
            if left == right or left in right.parents or right in left.parents:
                raise VerificationError(
                    "transition cache, receipt, and proposed outputs must be distinct and non-nested"
                )
    parents: list[tuple[Path, int]] = []
    for target in targets:
        parent, device = validate_retained_bundle_target(target)
        if Path(os.path.abspath(target)) != target:
            raise VerificationError("proposed lock output paths must be normalized")
        try:
            target.relative_to(repo_root)
        except ValueError:
            pass
        else:
            raise VerificationError(
                "proposed lock outputs must be outside the consumer checkout"
            )
        parents.append((parent, device))
    if parents[0] != parents[1]:
        raise VerificationError(
            "proposed lock outputs must share one trusted physical filesystem parent"
        )
    return canonical, producer, parents[0][0], parents[0][1]


def rollback_retained_file(target: Path, identity: tuple[int, int]) -> None:
    try:
        metadata = target.lstat()
    except FileNotFoundError:
        return
    if (
        target.is_symlink()
        or not stat.S_ISREG(metadata.st_mode)
        or metadata.st_nlink != 1
        or metadata.st_uid != os.geteuid()
        or (metadata.st_dev, metadata.st_ino) != identity
    ):
        raise VerificationError("retained lock output cannot be safely rolled back")
    target.unlink()
    fsync_directory(target.parent)


def rollback_transition_lock_outputs(args: argparse.Namespace) -> None:
    retained = tuple(getattr(args, "_transition_lock_output_identities", ()))
    failures: list[tuple[Path, tuple[int, int], BaseException]] = []
    for target, identity in reversed(retained):
        try:
            rollback_retained_file(target, tuple(identity))
        except BaseException as exc:
            failures.append((target, tuple(identity), exc))
    args._transition_lock_output_identities = tuple(
        (target, identity) for target, identity, _ in failures
    )
    args._transition_lock_output_authorities = tuple(
        authority
        for authority in getattr(args, "_transition_lock_output_authorities", ())
        if any(authority[0] == target for target, _, _ in failures)
    )
    if failures:
        raise VerificationError(
            "one or more proposed lock outputs could not be safely rolled back: "
            + "; ".join(f"{target}: {exc}" for target, _, exc in failures)
        )


def retain_transition_lock_outputs(
    args: argparse.Namespace,
    *,
    validated_targets: tuple[Path, Path, Path, int],
    canonical_bytes: bytes,
    producer_bytes: bytes,
) -> list[dict[str, Any]]:
    """Publish exact lock bytes with no-replace writes and all-or-none rollback."""

    canonical, producer, parent, parent_device = validated_targets
    staged: list[tuple[Path, tuple[int, int], Path, bytes, str]] = []
    retained: list[tuple[Path, tuple[int, int]]] = []
    try:
        for target, payload, label in (
            (canonical, canonical_bytes, "proposed canonical package-plane lock"),
            (producer, producer_bytes, "proposed UI-owner package-plane lock"),
        ):
            descriptor, staging_name = tempfile.mkstemp(
                prefix=f".{target.name}.", suffix=".staging", dir=parent
            )
            staging = Path(staging_name)
            try:
                with os.fdopen(descriptor, "wb") as stream:
                    os.fchmod(stream.fileno(), 0o600)
                    stream.write(payload)
                    stream.flush()
                    os.fsync(stream.fileno())
                    metadata = os.fstat(stream.fileno())
                    identity = (metadata.st_dev, metadata.st_ino)
                if metadata.st_dev != parent_device:
                    raise VerificationError(
                        "proposed lock staging is cross-filesystem"
                    )
                inventory = secure_regular_file_inventory(
                    staging, label=f"{label} staging"
                )
                if (
                    inventory["sha256"] != hashlib.sha256(payload).hexdigest()
                    or inventory["sizeBytes"] != len(payload)
                ):
                    raise VerificationError(f"{label} staging bytes differ")
                staged.append((staging, identity, target, payload, label))
            except BaseException:
                try:
                    staging.unlink()
                except FileNotFoundError:
                    pass
                raise
        for staging, identity, target, _, _ in staged:
            atomic_rename_noreplace(staging, target)
            retained.append((target, identity))
            fsync_directory(parent)
        rows: list[dict[str, Any]] = []
        for _, identity, target, payload, label in staged:
            inventory = secure_regular_file_inventory(target, label=label)
            metadata = target.lstat()
            if (
                (metadata.st_dev, metadata.st_ino) != identity
                or inventory["sha256"] != hashlib.sha256(payload).hexdigest()
                or inventory["sizeBytes"] != len(payload)
            ):
                raise VerificationError(f"{label} changed after retention")
            rows.append(inventory)
        args._transition_lock_output_identities = tuple(retained)
        args._transition_lock_output_authorities = tuple(
            (target, identity, payload)
            for _, identity, target, payload, _ in staged
        )
        return rows
    except BaseException:
        rollback_error: BaseException | None = None
        for target, identity in reversed(retained):
            try:
                rollback_retained_file(target, identity)
            except BaseException as exc:
                rollback_error = rollback_error or exc
        if rollback_error is not None:
            raise VerificationError(
                f"proposed lock output rollback was unsafe: {rollback_error}"
            ) from rollback_error
        raise
    finally:
        for staging, _, _, _, _ in staged:
            try:
                staging.unlink()
            except FileNotFoundError:
                pass


def open_verified_transition_lock_outputs(
    args: argparse.Namespace,
) -> tuple[tuple[Path, int, tuple[int, int], bytes], ...]:
    authorities = tuple(
        getattr(args, "_transition_lock_output_authorities", ())
    )
    identities = tuple(getattr(args, "_transition_lock_output_identities", ()))
    if not authorities:
        if identities:
            raise VerificationError(
                "proposed lock output byte authority is unavailable"
            )
        return ()
    if tuple((target, identity) for target, identity, _ in authorities) != identities:
        raise VerificationError("proposed lock output authority identities differ")
    opened: list[tuple[Path, int, tuple[int, int], bytes]] = []
    try:
        for target, identity, expected_bytes in authorities:
            descriptor = os.open(
                target,
                os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0),
            )
            opened.append((target, descriptor, identity, expected_bytes))
            metadata = os.fstat(descriptor)
            path_metadata = target.lstat()
            if (
                not stat.S_ISREG(metadata.st_mode)
                or metadata.st_nlink != 1
                or metadata.st_uid != os.geteuid()
                or stat.S_IMODE(metadata.st_mode) != 0o600
                or (metadata.st_dev, metadata.st_ino) != identity
                or target.is_symlink()
                or (path_metadata.st_dev, path_metadata.st_ino) != identity
            ):
                raise VerificationError(
                    "proposed lock output identity changed before receipt commit"
                )
            consumed = bytearray()
            while chunk := os.read(descriptor, 1024 * 1024):
                consumed.extend(chunk)
            if bytes(consumed) != expected_bytes:
                raise VerificationError(
                    "proposed lock output bytes changed before receipt commit"
                )
        return tuple(opened)
    except BaseException:
        for _, descriptor, _, _ in opened:
            os.close(descriptor)
        raise


def verify_open_transition_lock_outputs(
    opened: tuple[tuple[Path, int, tuple[int, int], bytes], ...],
) -> None:
    for target, descriptor, identity, expected_bytes in opened:
        os.lseek(descriptor, 0, os.SEEK_SET)
        consumed = bytearray()
        while chunk := os.read(descriptor, 1024 * 1024):
            consumed.extend(chunk)
        metadata = os.fstat(descriptor)
        try:
            path_metadata = target.lstat()
        except FileNotFoundError as exc:
            raise VerificationError(
                "proposed lock output disappeared during receipt commit"
            ) from exc
        if (
            not stat.S_ISREG(metadata.st_mode)
            or metadata.st_nlink != 1
            or metadata.st_uid != os.geteuid()
            or stat.S_IMODE(metadata.st_mode) != 0o600
            or (metadata.st_dev, metadata.st_ino) != identity
            or target.is_symlink()
            or (path_metadata.st_dev, path_metadata.st_ino) != identity
            or bytes(consumed) != expected_bytes
        ):
            raise VerificationError(
                "proposed lock output changed during receipt commit"
            )


def open_verified_owner_package_cache(
    args: argparse.Namespace,
) -> dict[str, Any] | None:
    identity = getattr(args, "_produced_owner_cache_identity", None)
    expected_inventory = getattr(args, "_produced_owner_cache_inventory", None)
    target = getattr(args, "produce_owner_package_cache_output", None)
    if identity is None and expected_inventory is None:
        return None
    if identity is None or expected_inventory is None or target is None:
        raise VerificationError("produced owner-cache byte authority is unavailable")
    identity = tuple(identity)
    expected_inventory = copy.deepcopy(expected_inventory)
    directory_descriptor = os.open(
        target,
        os.O_RDONLY
        | getattr(os, "O_DIRECTORY", 0)
        | getattr(os, "O_NOFOLLOW", 0),
    )
    opened_files: list[tuple[Path, int, tuple[int, int], bytes]] = []
    try:
        directory_metadata = os.fstat(directory_descriptor)
        path_metadata = target.lstat()
        if (
            not stat.S_ISDIR(directory_metadata.st_mode)
            or directory_metadata.st_uid != os.geteuid()
            or (directory_metadata.st_dev, directory_metadata.st_ino) != identity
            or target.is_symlink()
            or (path_metadata.st_dev, path_metadata.st_ino) != identity
            or directory_asset_inventory(target) != expected_inventory
        ):
            raise VerificationError(
                "produced owner-cache identity or inventory changed before receipt commit"
            )
        for row in expected_inventory:
            relative = require_relative(row["path"], "produced owner-cache path")
            path = target / relative
            descriptor = os.open(
                path,
                os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0),
            )
            metadata = os.fstat(descriptor)
            path_metadata = path.lstat()
            identity_row = (metadata.st_dev, metadata.st_ino)
            content = bytearray()
            while chunk := os.read(descriptor, 1024 * 1024):
                content.extend(chunk)
            captured = bytes(content)
            if (
                not stat.S_ISREG(metadata.st_mode)
                or metadata.st_nlink != 1
                or metadata.st_uid != os.geteuid()
                or path.is_symlink()
                or (path_metadata.st_dev, path_metadata.st_ino) != identity_row
                or len(captured) != row["sizeBytes"]
                or hashlib.sha256(captured).hexdigest() != row["sha256"]
            ):
                os.close(descriptor)
                raise VerificationError(
                    "produced owner-cache bytes changed before receipt commit"
                )
            opened_files.append((path, descriptor, identity_row, captured))
        if directory_asset_inventory(target) != expected_inventory:
            raise VerificationError(
                "produced owner-cache inventory changed during receipt capture"
            )
        return {
            "descriptor": directory_descriptor,
            "files": tuple(opened_files),
            "identity": identity,
            "inventory": expected_inventory,
            "target": target,
        }
    except BaseException:
        for _, descriptor, _, _ in opened_files:
            os.close(descriptor)
        os.close(directory_descriptor)
        raise


def verify_open_owner_package_cache(opened: dict[str, Any] | None) -> None:
    if opened is None:
        return
    target = opened["target"]
    identity = opened["identity"]
    metadata = os.fstat(opened["descriptor"])
    try:
        path_metadata = target.lstat()
    except FileNotFoundError as exc:
        raise VerificationError(
            "produced owner-cache disappeared during receipt commit"
        ) from exc
    if (
        not stat.S_ISDIR(metadata.st_mode)
        or metadata.st_uid != os.geteuid()
        or (metadata.st_dev, metadata.st_ino) != identity
        or target.is_symlink()
        or (path_metadata.st_dev, path_metadata.st_ino) != identity
        or directory_asset_inventory(target) != opened["inventory"]
    ):
        raise VerificationError("produced owner-cache changed during receipt commit")
    for path, descriptor, file_identity, expected_bytes in opened["files"]:
        os.lseek(descriptor, 0, os.SEEK_SET)
        content = bytearray()
        while chunk := os.read(descriptor, 1024 * 1024):
            content.extend(chunk)
        metadata = os.fstat(descriptor)
        try:
            path_metadata = path.lstat()
        except FileNotFoundError as exc:
            raise VerificationError(
                "produced owner-cache file disappeared during receipt commit"
            ) from exc
        if (
            not stat.S_ISREG(metadata.st_mode)
            or metadata.st_nlink != 1
            or metadata.st_uid != os.geteuid()
            or (metadata.st_dev, metadata.st_ino) != file_identity
            or path.is_symlink()
            or (path_metadata.st_dev, path_metadata.st_ino) != file_identity
            or bytes(content) != expected_bytes
        ):
            raise VerificationError(
                "produced owner-cache file changed during receipt commit"
            )


def close_open_owner_package_cache(opened: dict[str, Any] | None) -> None:
    if opened is None:
        return
    for _, descriptor, _, _ in opened["files"]:
        os.close(descriptor)
    os.close(opened["descriptor"])


def open_verified_receipt_output(
    path: Path,
    identity: tuple[int, int],
    expected_bytes: bytes,
) -> tuple[Path, int, tuple[int, int], bytes]:
    descriptor = os.open(
        path,
        os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0),
    )
    try:
        metadata = os.fstat(descriptor)
        path_metadata = path.lstat()
        content = bytearray()
        while chunk := os.read(descriptor, 1024 * 1024):
            content.extend(chunk)
        if (
            not stat.S_ISREG(metadata.st_mode)
            or metadata.st_nlink != 1
            or metadata.st_uid != os.geteuid()
            or stat.S_IMODE(metadata.st_mode) != 0o600
            or (metadata.st_dev, metadata.st_ino) != identity
            or path.is_symlink()
            or (path_metadata.st_dev, path_metadata.st_ino) != identity
            or bytes(content) != expected_bytes
        ):
            raise VerificationError("receipt output bytes changed after retention")
        return path, descriptor, identity, expected_bytes
    except BaseException:
        os.close(descriptor)
        raise


def verify_open_receipt_output(
    opened: tuple[Path, int, tuple[int, int], bytes],
) -> None:
    path, descriptor, identity, expected_bytes = opened
    os.lseek(descriptor, 0, os.SEEK_SET)
    content = bytearray()
    while chunk := os.read(descriptor, 1024 * 1024):
        content.extend(chunk)
    metadata = os.fstat(descriptor)
    try:
        path_metadata = path.lstat()
    except FileNotFoundError as exc:
        raise VerificationError("receipt output disappeared during final verification") from exc
    if (
        not stat.S_ISREG(metadata.st_mode)
        or metadata.st_nlink != 1
        or metadata.st_uid != os.geteuid()
        or stat.S_IMODE(metadata.st_mode) != 0o600
        or (metadata.st_dev, metadata.st_ino) != identity
        or path.is_symlink()
        or (path_metadata.st_dev, path_metadata.st_ino) != identity
        or bytes(content) != expected_bytes
    ):
        raise VerificationError("receipt output changed during final verification")


def verify_joint_generation_outputs(
    opened_transition_outputs: tuple[
        tuple[Path, int, tuple[int, int], bytes], ...
    ],
    opened_owner_cache: dict[str, Any] | None,
    opened_receipt: tuple[Path, int, tuple[int, int], bytes],
) -> None:
    """Point-in-time joint verification immediately before descriptors close."""

    verify_open_transition_lock_outputs(opened_transition_outputs)
    verify_open_owner_package_cache(opened_owner_cache)
    verify_open_receipt_output(opened_receipt)


def validate_transition_receipt_bindings(
    args: argparse.Namespace,
    receipt: dict[str, Any],
    opened_cache: dict[str, Any] | None,
) -> None:
    authorities = tuple(
        getattr(args, "_transition_lock_output_authorities", ())
    )
    if not authorities:
        return
    transition = receipt.get("sealedNextAuthorityTransition")
    if not isinstance(transition, dict):
        raise VerificationError("transition receipt authority is missing")
    expected_rows = [
        {
            "path": str(target),
            "sha256": hashlib.sha256(payload).hexdigest(),
            "sizeBytes": len(payload),
        }
        for target, _, payload in authorities
    ]
    if transition.get("proposedLockOutputs") != expected_rows:
        raise VerificationError("transition receipt proposed lock rows differ")
    if (
        receipt.get("proposedCanonicalLockSha256") != expected_rows[0]["sha256"]
        or receipt.get("proposedProducerLockSha256") != expected_rows[1]["sha256"]
    ):
        raise VerificationError("transition receipt proposed lock digests differ")
    if opened_cache is None or receipt.get("targetPath") != str(opened_cache["target"]):
        raise VerificationError("transition receipt owner-cache target differs")
    manifest_rows = [
        row
        for row in opened_cache["files"]
        if row[0].relative_to(opened_cache["target"]).as_posix()
        == "owner-package-cache.json"
    ]
    if len(manifest_rows) != 1:
        raise VerificationError("transition owner-cache manifest is not exact")
    try:
        manifest = json.loads(manifest_rows[0][3])
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise VerificationError("transition owner-cache manifest is invalid") from exc
    if receipt.get("cacheKey") != manifest.get("cacheKey"):
        raise VerificationError("transition receipt owner-cache key differs")


def require_clean_consumer_head(
    consumer: Path,
    environment: dict[str, str],
    expected_commit: str,
) -> None:
    head = run(
        [str(TRUSTED_GIT), "rev-parse", "HEAD"],
        cwd=consumer,
        environment=environment,
        capture=True,
    ).stdout.strip()
    status = run(
        [str(TRUSTED_GIT), "status", "--porcelain"],
        cwd=consumer,
        environment=environment,
        capture=True,
    ).stdout
    if head != expected_commit or status:
        raise VerificationError("consumer commit or clean state changed during retention")


def retain_owner_package_cache_transaction(
    *,
    staging: Path,
    output: Path,
    parent: Path,
    parent_device: int,
    staging_identity: tuple[int, int],
    final_inventory: list[dict[str, Any]],
    repo_root: Path,
    environment: dict[str, str],
    expected_commit: str,
) -> None:
    require_clean_consumer_head(repo_root, environment, expected_commit)
    fsync_asset_tree(staging)
    require_same_filesystem(parent_device, staging)
    require_clean_consumer_head(repo_root, environment, expected_commit)
    renamed = False
    try:
        atomic_rename_noreplace(staging, output)
        renamed = True
        fsync_directory(parent)
        output_metadata = output.lstat()
        if (
            output.is_symlink()
            or not stat.S_ISDIR(output_metadata.st_mode)
            or (output_metadata.st_dev, output_metadata.st_ino) != staging_identity
            or directory_asset_inventory(output) != final_inventory
        ):
            raise VerificationError(
                "produced owner-package cache changed after retention"
            )
    except BaseException:
        if renamed:
            rollback_retained_bundle(output, staging_identity)
        raise


def capture_consumer_authority(
    repo_root: Path,
    supplied_lock: Path,
) -> tuple[str, Path, bytes, dict[str, Any]]:
    canonical_lock = repo_root / CANONICAL_PACKAGE_PLANE_LOCK
    try:
        supplied_resolved = supplied_lock.resolve(strict=True)
        canonical_resolved = canonical_lock.resolve(strict=True)
    except OSError as exc:
        raise VerificationError("canonical in-repo package-plane lock is unavailable") from exc
    if supplied_lock.is_symlink() or canonical_lock.is_symlink() or supplied_resolved != canonical_resolved:
        raise VerificationError("--lock must name the canonical in-repo package-plane lock")
    top_level = subprocess.run(
        [str(TRUSTED_GIT), "rev-parse", "--show-toplevel"],
        cwd=repo_root,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        check=True,
    ).stdout.strip()
    if Path(top_level).resolve(strict=True) != repo_root:
        raise VerificationError("consumer repository root is not the exact Git top-level")
    head = subprocess.run(
        [str(TRUSTED_GIT), "rev-parse", "HEAD"],
        cwd=repo_root,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        check=True,
    ).stdout.strip()
    status = subprocess.run(
        [str(TRUSTED_GIT), "status", "--porcelain"],
        cwd=repo_root,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        check=True,
    ).stdout
    if not COMMIT_RE.fullmatch(head) or status:
        raise VerificationError("consumer checkout must have one exact clean commit")
    lock_bytes = secure_regular_file_bytes(
        canonical_lock,
        label="canonical consumer package-plane lock",
    )
    lock_inventory = secure_regular_file_inventory(
        canonical_lock,
        label="canonical consumer package-plane lock",
        receipt_path=CANONICAL_PACKAGE_PLANE_LOCK.as_posix(),
    )
    committed_lock_bytes = subprocess.run(
        [
            str(TRUSTED_GIT),
            "show",
            f"{head}:{CANONICAL_PACKAGE_PLANE_LOCK.as_posix()}",
        ],
        cwd=repo_root,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        check=True,
    ).stdout
    final_status = subprocess.run(
        [str(TRUSTED_GIT), "status", "--porcelain"],
        cwd=repo_root,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        check=True,
    ).stdout
    if lock_bytes != committed_lock_bytes or final_status:
        raise VerificationError("canonical consumer lock is not the exact captured HEAD bytes")
    return head, canonical_lock, lock_bytes, lock_inventory


def require_ui_owner_recipe_authority(
    repo_root: Path,
    *,
    sealed_commit: str,
    locked_recipe_commit: str,
    producer_lock_recipe_commit: str,
) -> None:
    failure = "UI-owner recipe authority is not the exact sealed preseal topology"
    if (
        not COMMIT_RE.fullmatch(sealed_commit)
        or not COMMIT_RE.fullmatch(locked_recipe_commit)
        or producer_lock_recipe_commit != locked_recipe_commit
    ):
        raise VerificationError(failure)

    def git_output(*arguments: str) -> str:
        completed = subprocess.run(
            [str(TRUSTED_GIT), "--no-replace-objects", *arguments],
            cwd=repo_root,
            text=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            check=False,
        )
        output = completed.stdout.strip()
        if completed.returncode != 0 or not output:
            raise VerificationError(failure)
        return output

    def git_bytes(*arguments: str) -> bytes:
        completed = subprocess.run(
            [str(TRUSTED_GIT), "--no-replace-objects", *arguments],
            cwd=repo_root,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            check=False,
        )
        if completed.returncode != 0:
            raise VerificationError(failure)
        return completed.stdout

    def commit_parents(commit: str) -> list[str]:
        revision = git_output("rev-list", "--parents", "-n", "1", commit).split()
        if (
            not revision
            or revision[0] != commit
            or any(not COMMIT_RE.fullmatch(value) for value in revision)
        ):
            raise VerificationError(failure)
        return revision[1:]

    current_head = git_output("rev-parse", "HEAD")
    current_status = subprocess.run(
        [str(TRUSTED_GIT), "--no-replace-objects", "status", "--porcelain"],
        cwd=repo_root,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        check=False,
    )
    if (
        current_head != sealed_commit
        or current_status.returncode != 0
        or current_status.stdout
    ):
        raise VerificationError(failure)

    # A retained marker fixes the original recipe identity even when a caller
    # presents the publication merge itself as the locked recipe.
    split_preseal = load_split_preseal_verifier()
    try:
        split_preseal.validate_marker_seal_topology(
            repo_root, sealed_commit=sealed_commit, locked_recipe_commit=locked_recipe_commit
        )
    except split_preseal.PresealError as exc:
        raise VerificationError(failure) from exc

    sealed_parents = commit_parents(sealed_commit)
    if len(sealed_parents) == 1:
        seal_commit = sealed_commit
    elif len(sealed_parents) == 2:
        base_commit, seal_commit = sealed_parents
    else:
        raise VerificationError(failure)

    recipe_parents = commit_parents(seal_commit)
    if len(recipe_parents) != 1:
        raise VerificationError(failure)
    recipe_parent = recipe_parents[0]
    if recipe_parent != locked_recipe_commit:
        # A seal may directly extend the authenticated marker publication on
        # protected main; its locks still identify the original recipe.
        split_preseal = load_split_preseal_verifier()
        try:
            published_marker = split_preseal.validate_existing_sealed_marker(
                repo_root, sealed_commit
            )
        except split_preseal.PresealError as exc:
            raise VerificationError(failure) from exc
        if published_marker != locked_recipe_commit or (
            len(sealed_parents) == 2 and base_commit != recipe_parent
        ):
            raise VerificationError(failure)
    elif len(sealed_parents) == 2:
        ancestry = subprocess.run(
            [
                str(TRUSTED_GIT),
                "--no-replace-objects",
                "merge-base",
                "--is-ancestor",
                base_commit,
                locked_recipe_commit,
            ],
            cwd=repo_root,
            text=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            check=False,
        )
        if ancestry.returncode != 0:
            # A protected merge of the exact preseal marker is not an ancestor
            # of that marker. Authenticate its complete unchanged transaction;
            # equal trees or reversed/arbitrary ancestry alone are insufficient.
            split_preseal = load_split_preseal_verifier()
            try:
                published_marker = split_preseal.validate_existing_unsealed_marker(
                    repo_root, base_commit
                )
            except split_preseal.PresealError as exc:
                raise VerificationError(failure) from exc
            if published_marker != locked_recipe_commit:
                raise VerificationError(failure)
    if git_output("rev-parse", f"{sealed_commit}^{{tree}}") != git_output(
        "rev-parse", f"{seal_commit}^{{tree}}"
    ):
        raise VerificationError(failure)
    for lock_path in (
        CANONICAL_PACKAGE_PLANE_LOCK.as_posix(),
        UI_OWNER_PRODUCER_LOCK_PATH,
    ):
        if git_output("rev-parse", f"{sealed_commit}:{lock_path}") != git_output(
            "rev-parse", f"{seal_commit}:{lock_path}"
        ):
            raise VerificationError(failure)
        if secure_regular_file_bytes(
            repo_root / lock_path,
            label=f"current {lock_path} authority",
        ) != git_bytes("show", f"{seal_commit}:{lock_path}"):
            raise VerificationError(failure)


def clone_exact_consumer(
    repo_root: Path,
    consumer: Path,
    consumer_parent: Path,
    environment: dict[str, str],
    expected_commit: str,
    expected_lock_bytes: bytes,
) -> dict[str, Any]:
    run(
        [
            str(TRUSTED_GIT),
            "clone",
            "--quiet",
            "--no-local",
            "--no-checkout",
            str(repo_root),
            str(consumer),
        ],
        cwd=consumer_parent,
        environment=environment,
    )
    run(
        [str(TRUSTED_GIT), "checkout", "--quiet", "--detach", expected_commit],
        cwd=consumer,
        environment=environment,
    )
    require_clean_consumer_head(consumer, environment, expected_commit)
    cloned_lock = consumer / CANONICAL_PACKAGE_PLANE_LOCK
    cloned_lock_bytes = secure_regular_file_bytes(
        cloned_lock,
        label="cloned consumer package-plane lock",
    )
    if cloned_lock_bytes != expected_lock_bytes:
        raise VerificationError("cloned consumer lock bytes differ from captured authority")
    return secure_regular_file_inventory(
        cloned_lock,
        label="cloned consumer package-plane lock",
        receipt_path=CANONICAL_PACKAGE_PLANE_LOCK.as_posix(),
    )


def copy_regular_file_exact(source: Path, target: Path) -> None:
    source_before = secure_regular_file_inventory(source, label="retained source file")
    source_metadata = source.lstat()
    if target.exists() or target.is_symlink():
        raise VerificationError("retained copy target must be absent")
    source_descriptor = os.open(
        source,
        os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0),
    )
    try:
        opened_source_metadata = os.fstat(source_descriptor)
        if _stable_file_identity(source_metadata) != _stable_file_identity(
            opened_source_metadata
        ):
            raise VerificationError("retained source changed before copy")
        target_descriptor = os.open(
            target,
            os.O_WRONLY
            | os.O_CREAT
            | os.O_EXCL
            | getattr(os, "O_NOFOLLOW", 0),
            0o600,
        )
        try:
            while chunk := os.read(source_descriptor, 1024 * 1024):
                offset = 0
                while offset < len(chunk):
                    written = os.write(target_descriptor, chunk[offset:])
                    if written <= 0:
                        raise VerificationError("retained exact-byte copy was partial")
                    offset += written
            os.fchmod(target_descriptor, 0o600)
            os.fsync(target_descriptor)
        finally:
            os.close(target_descriptor)
        if _stable_file_identity(opened_source_metadata) != _stable_file_identity(
            os.fstat(source_descriptor)
        ):
            raise VerificationError("retained source changed during copy")
    finally:
        os.close(source_descriptor)
    source_after = secure_regular_file_inventory(source, label="retained source file")
    target_after = secure_regular_file_inventory(target, label="retained copied file")
    if source_before != source_after or (
        source_before["sha256"],
        source_before["sizeBytes"],
    ) != (
        target_after["sha256"],
        target_after["sizeBytes"],
    ):
        raise VerificationError("retained exact-byte copy inventory differs")
    target_metadata = target.lstat()
    if (
        (source_metadata.st_dev, source_metadata.st_ino)
        == (target_metadata.st_dev, target_metadata.st_ino)
        or target_metadata.st_nlink != 1
        or stat.S_IMODE(target_metadata.st_mode) != 0o600
    ):
        raise VerificationError("retained copy is not a distinct mode-0600 inode")


def copy_inventory_tree(
    source_root: Path,
    target_root: Path,
    expected_inventory: list[dict[str, Any]],
) -> list[dict[str, Any]]:
    if target_root.exists() or target_root.is_symlink():
        raise VerificationError("retained inventory target must be absent")
    target_root.mkdir(mode=0o700)
    source_before = directory_asset_inventory(source_root)
    require_inventory_unchanged(expected_inventory, source_before)
    for row in source_before:
        relative = require_relative(row["path"], "retained inventory path")
        source = source_root / relative
        target = target_root / relative
        missing_parents: list[Path] = []
        current = target.parent
        while current != target_root and not current.exists():
            missing_parents.append(current)
            current = current.parent
        for directory in reversed(missing_parents):
            directory.mkdir(mode=0o700)
        copy_regular_file_exact(source, target)
    source_after = directory_asset_inventory(source_root)
    require_inventory_unchanged(source_before, source_after)
    copied = directory_asset_inventory(target_root)
    require_inventory_unchanged(source_after, copied)
    return copied


def package_rows_as_asset_rows(rows: list[dict[str, Any]]) -> list[dict[str, Any]]:
    return [
        {
            "path": row["fileName"],
            "sha256": row["sha256"],
            "sizeBytes": row["sizeBytes"],
        }
        for row in rows
    ]


def publish_and_retain_windows_bundle(
    target: Path,
    *,
    consumer: Path,
    core_content_root: Path,
    consumer_commit: str,
    consumer_config: Path,
    consumer_lock_inventory: dict[str, Any],
    environment: dict[str, str],
    expected_feed_inventory: list[dict[str, Any]],
    expected_names: set[str],
    feed: Path,
    locked_package_sha256: dict[str, str],
    release_version: str,
    release_channel: str,
) -> dict[str, Any]:
    release_version, release_channel = require_windows_release_authority(
        release_version,
        release_channel,
    )
    parent, parent_device = validate_retained_bundle_target(target)
    staging = Path(tempfile.mkdtemp(prefix=".chummer-win-retain-", dir=parent))
    publish_output = Path(
        tempfile.mkdtemp(prefix="chummer-win-publish-", dir=consumer.parent)
    )
    retained = False
    initial_staging_metadata = staging.lstat()
    staging_identity: tuple[int, int] = (
        initial_staging_metadata.st_dev,
        initial_staging_metadata.st_ino,
    )
    publish_output_metadata = publish_output.lstat()
    publish_output_identity = (
        publish_output_metadata.st_dev,
        publish_output_metadata.st_ino,
    )
    try:
        staging_metadata = require_same_filesystem(parent_device, staging)
        staging_identity = (staging_metadata.st_dev, staging_metadata.st_ino)
        require_clean_consumer_head(consumer, environment, consumer_commit)
        feed_before = package_inventory(feed, expected_names, locked_package_sha256)
        require_inventory_unchanged(expected_feed_inventory, feed_before)
        config_before = exact_file_inventory(consumer_config)
        assets_before = directory_asset_inventory(publish_output)
        if assets_before:
            raise VerificationError("Windows publish output staging was not empty")

        publish_arguments = [
            str(TRUSTED_BASH),
            "scripts/ai/with-package-plane.sh",
            "publish",
            WINDOWS_PUBLISH_PROJECT,
            "-c",
            "Release",
            "-f",
            WINDOWS_PUBLISH_FRAMEWORK,
            "-r",
            WINDOWS_PUBLISH_RID,
            "--self-contained",
            "true",
            f"-p:ChummerDesktopReleaseVersion={release_version}",
            f"-p:ChummerDesktopReleaseChannel={release_channel}",
            f"-p:ChummerCoreContentSource={core_content_root}",
            f"-p:ChummerContentPython={TRUSTED_PYTHON3}",
            "--output",
            str(publish_output),
            "-warnaserror:NU1603,NU1608",
            "--disable-build-servers",
            "--nologo",
            "-v",
            "minimal",
        ]
        run(publish_arguments, cwd=consumer, environment=environment)

        feed_after = package_inventory(feed, expected_names, locked_package_sha256)
        require_inventory_unchanged(feed_before, feed_after)
        config_after = exact_file_inventory(consumer_config)
        if config_before != config_after:
            raise VerificationError("same-run NuGet config changed during Windows publish")
        assets_after = directory_asset_inventory(publish_output)
        validate_windows_asset_inventory(assets_after)
        asset_names = {row["path"] for row in assets_after}
        if not REQUIRED_WINDOWS_PUBLISH_ASSETS.issubset(asset_names):
            raise VerificationError("Windows publish closure is missing required desktop assets")
        require_clean_consumer_head(consumer, environment, consumer_commit)

        retained_assets_root = staging / "assets"
        retained_feed_root = staging / "feed"
        retained_config_root = staging / "config"
        retained_assets = copy_inventory_tree(
            publish_output,
            retained_assets_root,
            assets_after,
        )
        validate_windows_asset_inventory(retained_assets)
        copied_feed_assets = copy_inventory_tree(
            feed,
            retained_feed_root,
            package_rows_as_asset_rows(feed_after),
        )
        retained_feed = package_inventory(
            retained_feed_root,
            expected_names,
            locked_package_sha256,
        )
        require_inventory_unchanged(feed_after, retained_feed)
        require_inventory_unchanged(
            package_rows_as_asset_rows(retained_feed),
            copied_feed_assets,
        )
        retained_config_root.mkdir(mode=0o700)
        retained_config_path = retained_config_root / "NuGet.Config"
        write_nuget_config(retained_config_path, target / "feed")
        retained_config_path.chmod(0o600)
        retained_config_inventory = secure_regular_file_inventory(
            retained_config_path,
            label="retained NuGet config",
            receipt_path=str(target / "config" / "NuGet.Config"),
        )

        manifest_payload = {
            "assetInventory": {
                "afterPublish": assets_after,
                "afterPublishCount": len(assets_after),
                "afterPublishSha256": inventory_sha256(assets_after),
                "beforePublish": assets_before,
                "beforePublishCount": len(assets_before),
                "beforePublishSha256": inventory_sha256(assets_before),
                "retained": retained_assets,
                "retainedCount": len(retained_assets),
                "retainedSha256": inventory_sha256(retained_assets),
            },
            "atomicallyRetained": True,
            "authoritative": True,
            "buildNugetConfigEvidence": {
                "afterPublish": config_after,
                "beforePublish": config_before,
                "ephemeralBuildPath": True,
            },
            "consumerCommit": consumer_commit,
            "contractName": RETAINED_WINDOWS_BUNDLE_CONTRACT,
            "contractVersion": 2,
            "deterministicRepacking": False,
            "feedInventory": {
                "afterPublish": feed_after,
                "afterPublishCount": len(feed_after),
                "afterPublishSha256": inventory_sha256(feed_after),
                "beforePublish": feed_before,
                "beforePublishCount": len(feed_before),
                "beforePublishSha256": inventory_sha256(feed_before),
                "ephemeralBuildPath": str(feed),
                "retained": retained_feed,
                "retainedCount": len(retained_feed),
                "retainedPath": str(target / "feed"),
                "retainedSha256": inventory_sha256(retained_feed),
            },
            "generatedAt": datetime.now(UTC)
            .replace(microsecond=0)
            .isoformat()
            .replace("+00:00", "Z"),
            "packagePlaneLock": consumer_lock_inventory,
            "publish": {
                "arguments": publish_arguments,
                "executableAuthority": {
                    "bash": str(TRUSTED_BASH),
                    "git": str(TRUSTED_GIT),
                    "path": environment["PATH"],
                    "python3": str(TRUSTED_PYTHON3),
                },
                "framework": WINDOWS_PUBLISH_FRAMEWORK,
                "project": WINDOWS_PUBLISH_PROJECT,
                "projectSha256": source_digest(consumer / WINDOWS_PUBLISH_PROJECT),
                "runtimeIdentifier": WINDOWS_PUBLISH_RID,
                "releaseChannel": release_channel,
                "releaseVersion": release_version,
                "selfContained": True,
                "shell": False,
                "status": "passed",
            },
            "releaseEligibility": {
                "eligible": False,
                "reason": (
                    "native packaging, candidate sealing, upload, and deployment "
                    "gates are outside this verifier"
                ),
            },
            "release": {
                "channel": release_channel,
                "version": release_version,
            },
            "retainedNugetConfig": {
                **retained_config_inventory,
                "packageSource": str(target / "feed"),
                "usableAtRetainedTarget": True,
            },
            "sourceHeadChecks": {
                "afterPublish": consumer_commit,
                "beforePublish": consumer_commit,
                "clean": True,
            },
            "status": "passed",
            "targetPath": str(target),
        }
        manifest_path = staging / "manifest.json"
        exact_write_receipt(manifest_path, manifest_payload)
        manifest_inventory = secure_regular_file_inventory(
            manifest_path,
            label="retained authoritative manifest",
            receipt_path=str(target / "manifest.json"),
        )

        top_level = {path.name for path in staging.iterdir()}
        if top_level != {"assets", "config", "feed", "manifest.json"}:
            raise VerificationError("retained bundle contains an unexpected top-level entry")

        fsync_asset_tree(staging)
        require_same_filesystem(parent_device, staging)
        require_inventory_unchanged(
            retained_assets,
            directory_asset_inventory(retained_assets_root),
        )
        require_inventory_unchanged(
            retained_feed,
            package_inventory(retained_feed_root, expected_names, locked_package_sha256),
        )
        if retained_config_inventory != secure_regular_file_inventory(
            retained_config_path,
            label="retained NuGet config",
            receipt_path=str(target / "config" / "NuGet.Config"),
        ):
            raise VerificationError("retained NuGet config changed before atomic rename")
        if manifest_inventory != secure_regular_file_inventory(
            manifest_path,
            label="retained authoritative manifest",
            receipt_path=str(target / "manifest.json"),
        ):
            raise VerificationError("retained authoritative manifest changed before atomic rename")
        bundle_before_rename = directory_asset_inventory(staging)
        staging_metadata = staging.lstat()
        staging_identity = (staging_metadata.st_dev, staging_metadata.st_ino)
        atomic_rename_noreplace(staging, target)
        retained = True
        fsync_directory(parent)

        retained_metadata = target.lstat()
        if (
            target.is_symlink()
            or not stat.S_ISDIR(retained_metadata.st_mode)
            or (retained_metadata.st_dev, retained_metadata.st_ino) != staging_identity
        ):
            raise VerificationError("atomically retained bundle identity changed")
        final_assets = directory_asset_inventory(target / "assets")
        validate_windows_asset_inventory(final_assets)
        final_feed = package_inventory(
            target / "feed", expected_names, locked_package_sha256
        )
        final_config = secure_regular_file_inventory(
            target / "config" / "NuGet.Config",
            label="final retained NuGet config",
            receipt_path=str(target / "config" / "NuGet.Config"),
        )
        final_manifest = secure_regular_file_inventory(
            target / "manifest.json",
            label="final retained authoritative manifest",
            receipt_path=str(target / "manifest.json"),
        )
        require_inventory_unchanged(retained_assets, final_assets)
        require_inventory_unchanged(retained_feed, final_feed)
        if retained_config_inventory != final_config or manifest_inventory != final_manifest:
            raise VerificationError("retained config or manifest inventory changed after rename")
        if load_json(target / "manifest.json") != manifest_payload:
            raise VerificationError("retained authoritative manifest content changed")
        final_bundle_inventory = directory_asset_inventory(target)
        require_inventory_unchanged(bundle_before_rename, final_bundle_inventory)
        fsync_directory(parent)
        return {
            "_retainedBundleIdentity": staging_identity,
            "atomicallyRetained": True,
            "authority": False,
            "bundleInventoryCount": len(final_bundle_inventory),
            "bundleInventorySha256": inventory_sha256(final_bundle_inventory),
            "consumerCommit": consumer_commit,
            "contractName": "chummer6-ui.retained-windows-publish-closure-pointer",
            "contractVersion": 2,
            "manifest": final_manifest,
            "manifestIsAuthoritative": True,
            "release": {
                "channel": release_channel,
                "version": release_version,
            },
            "status": "passed",
            "targetPath": str(target),
        }
    except BaseException as original_error:
        if retained:
            try:
                rollback_retained_bundle(target, staging_identity)
                retained = False
            except BaseException as rollback_error:
                raise VerificationError(
                    f"retained bundle verification failed and rollback was unsafe: {rollback_error}"
                ) from original_error
        raise
    finally:
        for owned_staging, owned_identity in (
            (publish_output, publish_output_identity),
            (staging, staging_identity),
        ):
            try:
                owned_staging.lstat()
            except FileNotFoundError:
                continue
            remove_owned_staging_tree(owned_staging, owned_identity)


def write_nuget_config(path: Path, feed: Path | None) -> None:
    configuration = ET.Element("configuration")
    package_sources = ET.SubElement(configuration, "packageSources")
    ET.SubElement(package_sources, "clear")
    package_source_mapping = ET.SubElement(configuration, "packageSourceMapping")
    if feed is not None:
        ET.SubElement(
            package_sources,
            "add",
            {"key": "same-run-local-feed", "value": str(feed)},
        )
        source = ET.SubElement(
            package_source_mapping,
            "packageSource",
            {"key": "same-run-local-feed"},
        )
        ET.SubElement(source, "package", {"pattern": "*"})
    ET.indent(configuration, space="  ")
    ET.ElementTree(configuration).write(
        path,
        encoding="utf-8",
        xml_declaration=True,
        short_empty_elements=True,
    )
    with path.open("ab") as stream:
        stream.write(b"\n")
    require_exact_nuget_config_source(path, feed)


def require_exact_nuget_config_source(path: Path, feed: Path | None) -> None:
    try:
        configuration = ET.parse(path).getroot()
    except (OSError, ET.ParseError) as exc:
        raise VerificationError("same-run NuGet config is unavailable or invalid XML") from exc
    if configuration.tag != "configuration" or configuration.attrib:
        raise VerificationError("same-run NuGet config root is not exact")
    package_sources = configuration.findall("packageSources")
    mappings = configuration.findall("packageSourceMapping")
    if len(package_sources) != 1 or len(mappings) != 1:
        raise VerificationError("same-run NuGet config sections are not exact")
    source_children = list(package_sources[0])
    mapping_children = list(mappings[0])
    expected_source_count = 2 if feed is not None else 1
    expected_mapping_count = 1 if feed is not None else 0
    if (
        len(source_children) != expected_source_count
        or source_children[0].tag != "clear"
        or source_children[0].attrib
        or len(mapping_children) != expected_mapping_count
    ):
        raise VerificationError("same-run NuGet config source cardinality is not exact")
    if feed is None:
        return
    add = source_children[1]
    mapping = mapping_children[0]
    if (
        add.tag != "add"
        or add.attrib
        != {"key": "same-run-local-feed", "value": str(feed)}
        or mapping.tag != "packageSource"
        or mapping.attrib != {"key": "same-run-local-feed"}
        or len(mapping) != 1
        or mapping[0].tag != "package"
        or mapping[0].attrib != {"pattern": "*"}
    ):
        raise VerificationError("same-run NuGet config package source differs")


# These reviewed Core trees store CRLF bytes despite their tracked text attribute.
# Do not extend this exception automatically when the current Core pin changes.
CORE_CRLF_CHECKOUT_AUTHORITIES = frozenset({
    ("https://github.com/ArchonMegalon/chummer6-core.git", "5cf6a882ed2cac96973160def7d1e2833e7edac5"),
    ("https://github.com/ArchonMegalon/chummer6-core.git", "9036fef3c726c8dffe7f99987e4b04ce0a3a1abc"),
    ("https://github.com/ArchonMegalon/chummer6-core.git", "5ff17bbc636ec160e26a46ef4a89eef73da37a3a"),
    ("https://github.com/ArchonMegalon/chummer6-core.git", "7867149e07344446a362616591de13f3d7bcab89"),
})


CORE_REVIEWED_CRLF_PATH_DIGESTS = {
    "7867149e07344446a362616591de13f3d7bcab89": "9c16408858d209ff229822e128422de85535ce620b6100cb11d5443aee040a68",
}


def require_clean_owner_checkout(
    owner: dict[str, str], root: Path, environment: dict[str, str]
) -> None:
    def git(*arguments: str) -> str:
        return run([str(TRUSTED_GIT), "--no-replace-objects", *arguments],
                   cwd=root, environment=environment, capture=True).stdout

    status_args = ("status", "--porcelain", "-z", "--untracked-files=all")
    status = git(*status_args)
    if not status:
        return
    message = f"owner checkout is dirty: {owner.get('directory', root.name)}"
    if ((owner["repository"], owner["commit"]) not in CORE_CRLF_CHECKOUT_AUTHORITIES
            or owner.get("directory", "chummer-core-engine") != "chummer-core-engine"
            or git("rev-parse", "HEAD").strip() != owner["commit"]
            or git("diff-index", "--cached", "--raw", "HEAD", "--")):
        raise VerificationError(message)

    rows = status.removesuffix("\0").split("\0")
    if any(not row.startswith(" M ") for row in rows):
        raise VerificationError(message)
    paths = [row[3:] for row in rows]
    expected_path_digest = CORE_REVIEWED_CRLF_PATH_DIGESTS.get(owner["commit"])
    if expected_path_digest is not None:
        # A fresh checkout may report any subset of this pin's 95 tracked CRLF
        # files as modified, depending on when Git refreshes their index stats.
        inventory = git("ls-files", "--eol", "-z", "--", "*.csproj", "*.resx", "Directory.Build.props")
        reviewed_paths = sorted(row.partition("\t")[2] for row in inventory.split("\0")
                                if row.startswith("i/crlf "))
        path_digest = hashlib.sha256("\0".join(reviewed_paths).encode("utf-8")).hexdigest()
        if path_digest != expected_path_digest or not set(paths).issubset(reviewed_paths):
            raise VerificationError(message)
        paths = reviewed_paths
    elif paths != ["Directory.Build.props"]:
        raise VerificationError(message)

    # Compare raw worktree bytes to both the committed blob and the stage-zero
    # index. Git's normalized diff alone cannot establish byte identity here.
    tree_rows = []
    index_rows = []
    identities = {}
    for relative in paths:
        path = root / relative
        metadata = path.lstat()
        if not stat.S_ISREG(metadata.st_mode) or metadata.st_mode & 0o111:
            raise VerificationError(message)
        identities[path] = _stable_file_identity(metadata)
        payload = secure_regular_file_bytes(path, label="Core checkout representation")
        if b"\r\n" not in payload:
            raise VerificationError(message)
        blob = hashlib.sha1(b"blob " + str(len(payload)).encode("ascii") + b"\0" + payload).hexdigest()
        tree_rows.append(f"100644 blob {blob}\t{relative}")
        index_rows.append(f"100644 {blob} 0\t{relative}")

    def entries(output: str) -> list[str]:
        return sorted(output.removesuffix("\0").split("\0"))

    if (entries(git("ls-tree", "-r", "-z", "HEAD", "--", *paths)) != sorted(tree_rows)
            or entries(git("ls-files", "--stage", "-z", "--", *paths)) != sorted(index_rows)):
        raise VerificationError(message)

    attributes = secure_regular_file_bytes(root / ".gitattributes", label="Core tracked attributes")
    attributes_blob = hashlib.sha1(
        b"blob " + str(len(attributes)).encode("ascii") + b"\0" + attributes
    ).hexdigest()
    expected_attributes = "".join(
        f"{relative}\0{name}\0{value}\0" for relative in paths
        for name, value in (("text", "set"), ("eol", "crlf"),
                            ("filter", "unspecified"), ("ident", "unspecified"))
    )
    if (git("ls-tree", "-z", "HEAD", "--", ".gitattributes")
            != f"100644 blob {attributes_blob}\t.gitattributes\0"
            or any(git("check-attr", *cached, "-z", "text", "eol", "filter", "ident", "--", *paths)
                   != expected_attributes for cached in ((), ("--cached",)))
            or git(*status_args) != status
            or git("rev-parse", "HEAD").strip() != owner["commit"]
            or git("diff-index", "--cached", "--raw", "HEAD", "--")
            or any(_stable_file_identity(path.lstat()) != identity for path, identity in identities.items())):
        raise VerificationError(message)


def owner_fetch_source(
    owner: dict[str, str], source_cache: Path | None, environment: dict[str, str]
) -> str:
    if source_cache is None:
        return "origin"
    if (not COMMIT_RE.fullmatch(owner["commit"]) or not source_cache.is_absolute()
            or source_cache.is_symlink() or source_cache.resolve(strict=True) != source_cache):
        raise VerificationError("owner source cache must be an exact physical directory")
    require_owned_traversable_directory(source_cache, "owner source cache")
    source = source_cache / owner["commit"]
    if source.is_symlink() or source.resolve(strict=True) != source:
        raise VerificationError("owner source cache checkout is not exact")
    require_owned_traversable_directory(source, "owner source checkout")
    git_directory = source / ".git"
    if (git_directory.is_symlink() or not git_directory.is_dir()
            or (git_directory / "objects/info/alternates").exists()):
        raise VerificationError("owner source cache must contain a standalone Git checkout")
    def inspect(*arguments: str) -> str:
        return run([str(TRUSTED_GIT), "--no-replace-objects", *arguments],
                   cwd=source, environment=environment, capture=True).stdout.strip()
    if (inspect("rev-parse", "--show-toplevel") != str(source)
            or inspect("rev-parse", "HEAD") != owner["commit"]
            or inspect("remote", "get-url", "origin") != owner["repository"]):
        raise VerificationError("owner source cache identity, origin or clean state differs")
    require_clean_owner_checkout(owner, source, environment)
    return str(source)


def acquire_owner(owner: dict[str, str], owners_root: Path, environment: dict[str, str],
                  source_cache: Path | None = None) -> Path:
    fetch_source = owner_fetch_source(owner, source_cache, environment)
    target = owners_root / owner["directory"]
    target.mkdir(mode=0o700)
    run([str(TRUSTED_GIT), "init", "--quiet"], cwd=target, environment=environment)
    run([str(TRUSTED_GIT), "remote", "add", "origin", owner["repository"]], cwd=target, environment=environment)
    run(
        [str(TRUSTED_GIT), "-c", "credential.helper=",
         "fetch", "--quiet", "--depth=1", fetch_source, owner["commit"]],
        cwd=target,
        environment=environment,
    )
    run([str(TRUSTED_GIT), "checkout", "--quiet", "--detach", "FETCH_HEAD"], cwd=target, environment=environment)
    actual = run([str(TRUSTED_GIT), "rev-parse", "HEAD"], cwd=target, environment=environment, capture=True).stdout.strip()
    if actual != owner["commit"]:
        raise VerificationError(f"owner checkout differs: {owner['directory']}")
    require_clean_owner_checkout(owner, target, environment)
    return target


def core_projection_content_inventory(
    root: Path, authority: dict[str, Any], environment: dict[str, str]
) -> dict[str, Any]:
    """Validate data-only Core input, not a source compilation or release proof."""
    if not root.is_absolute() or root.resolve(strict=True) != root or not root.is_dir():
        raise VerificationError("Core projection content root must be explicit, absolute and non-symlink")
    source = authority["runtimeSourceCommit"]
    recipe = authority["packageRecipeCommit"]
    if any(re.fullmatch(r"[0-9a-f]{40}", commit) is None for commit in (source, recipe)):
        raise VerificationError("Core projection content commits must be exact")

    def git(*arguments: str) -> str:
        return run([str(TRUSTED_GIT), "--no-replace-objects", *arguments], cwd=root,
                   environment=environment, capture=True).stdout

    if git("remote", "get-url", "origin").strip() != authority["repository"]:
        raise VerificationError("Core projection content repository differs")
    head = git("rev-parse", "HEAD").strip()
    if head not in (source, recipe):
        raise VerificationError("Core projection content checkout differs")
    # The resolver can discover customdata beside data even when no amend path
    # is configured. Bind it too, including untracked/ignored directory members.
    roots = ("Chummer/data", "Chummer/lang", "Chummer/customdata")
    expected: dict[str, str] = {}
    expected_directories = {"Chummer", *roots}
    for record in git("ls-tree", "-r", "-z", source, "--", *roots).split("\0"):
        if not record:
            continue
        metadata, name = record.split("\t", 1)
        mode, kind, blob = metadata.split()
        path = Path(name)
        if (mode not in ("100644", "100755") or kind != "blob"
            or path.is_absolute() or ".." in path.parts
            or name in expected or not any(name.startswith(item + "/") for item in roots)):
            raise VerificationError("Core projection content tree contains an unsafe member")
        expected[name] = blob
        expected_directories.update(parent.as_posix() for parent in path.parents if parent != Path("."))
    if "Chummer/data/settings.xml" not in expected:
        raise VerificationError("Core projection settings are missing from the source authority")
    if (root / "Chummer").is_symlink():
        raise VerificationError("Core projection content parent is a symlink")
    actual: set[str] = set()
    directories = {"Chummer"}
    for relative in roots:
        base = root / relative
        if base.is_symlink() or not base.is_dir():
            raise VerificationError("Core projection content directory is missing or unsafe")
        for directory, children, files in os.walk(base, followlinks=False):
            directory_path = Path(directory)
            directories.add(directory_path.relative_to(root).as_posix())
            for name in children:
                child = directory_path / name
                if child.is_symlink() or not child.is_dir():
                    raise VerificationError("Core projection content contains an unsafe directory")
            actual.update((directory_path / name).relative_to(root).as_posix() for name in files)
    if actual != expected.keys() or directories != expected_directories:
        raise VerificationError("Core projection content membership differs from source authority")
    members = []
    for relative, expected_blob in sorted(expected.items()):
        payload = secure_regular_file_bytes(root / relative, label="Core projection content")
        blob = hashlib.sha1(b"blob " + str(len(payload)).encode("ascii") + b"\0" + payload).hexdigest()
        if blob != expected_blob:
            raise VerificationError(f"Core projection content bytes differ: {relative}")
        members.append({"path": relative, "sha256": hashlib.sha256(payload).hexdigest(),
                        "sizeBytes": len(payload), "gitBlob": blob})
    return {
        "repository": authority["repository"], "checkoutCommit": head,
        "runtimeSourceCommit": source, "packageRecipeCommit": recipe,
        "sourceRoot": str(root), "usage": "read-only-rule-data-not-project-reference",
        "contentDirectories": list(roots), "fileCount": len(members),
        "contentInventorySha256": hashlib.sha256(encoded_json(members)).hexdigest(),
    }


def require_package_identity(
    path: Path,
    *,
    package_id: str,
    version: str,
    dependencies: dict[str, str],
) -> None:
    try:
        with ZipFile(path) as package:
            nuspec_names = [name for name in package.namelist() if name.endswith(".nuspec")]
            if len(nuspec_names) != 1:
                raise VerificationError(
                    f"UI-owner package must contain one nuspec: {path.name}"
                )
            document = ET.fromstring(package.read(nuspec_names[0]))
    except (BadZipFile, ET.ParseError, OSError) as exc:
        raise VerificationError(f"UI-owner package metadata is invalid: {path.name}") from exc
    metadata = next(
        (element for element in document.iter() if element.tag.rsplit("}", 1)[-1] == "metadata"),
        None,
    )
    if metadata is None:
        raise VerificationError(f"UI-owner package metadata is missing: {path.name}")

    def one_text(name: str) -> str | None:
        values = [
            (element.text or "").strip()
            for element in metadata
            if element.tag.rsplit("}", 1)[-1] == name
        ]
        return values[0] if len(values) == 1 else None

    if one_text("id") != package_id or one_text("version") != version:
        raise VerificationError(f"UI-owner package identity differs: {path.name}")
    actual_dependencies: dict[str, str] = {}
    for element in metadata.iter():
        if element.tag.rsplit("}", 1)[-1] != "dependency":
            continue
        dependency_id = element.attrib.get("id")
        dependency_version = element.attrib.get("version")
        if (
            not isinstance(dependency_id, str)
            or not dependency_id
            or not isinstance(dependency_version, str)
            or not dependency_version
            or dependency_id in actual_dependencies
        ):
            raise VerificationError(
                f"UI-owner package dependency metadata is invalid: {path.name}"
            )
        actual_dependencies[dependency_id] = dependency_version
    if actual_dependencies != dependencies:
        raise VerificationError(f"UI-owner package dependencies differ: {path.name}")


def _ui_owner_canonical_core_properties(package_id: str, version: str) -> bytes:
    core_namespace = (
        "http://schemas.openxmlformats.org/package/2006/metadata/core-properties"
    )
    dc_namespace = "http://purl.org/dc/elements/1.1/"
    ET.register_namespace("", core_namespace)
    ET.register_namespace("dc", dc_namespace)
    root = ET.Element(f"{{{core_namespace}}}coreProperties")
    fields = (
        (f"{{{dc_namespace}}}creator", package_id),
        (
            f"{{{dc_namespace}}}description",
            "Chummer deterministic UI-owner package-plane artifact",
        ),
        (f"{{{dc_namespace}}}identifier", package_id),
        (f"{{{core_namespace}}}version", version),
        (f"{{{core_namespace}}}keywords", ""),
        (f"{{{core_namespace}}}lastModifiedBy", "Chummer UI owner package plane v1"),
    )
    for name, value in fields:
        ET.SubElement(root, name).text = value
    ET.indent(root, space="  ")
    return ET.tostring(root, encoding="utf-8", xml_declaration=True)


def _ui_owner_canonical_relationships(
    package_id: str, core_properties_path: str
) -> bytes:
    ET.register_namespace("", UI_OWNER_RELATIONSHIPS_NAMESPACE)
    root = ET.Element(f"{{{UI_OWNER_RELATIONSHIPS_NAMESPACE}}}Relationships")
    relationships = (
        (UI_OWNER_MANIFEST_RELATIONSHIP, f"/{package_id}.nuspec"),
        (UI_OWNER_CORE_PROPERTIES_RELATIONSHIP, f"/{core_properties_path}"),
    )
    for relationship_type, target in sorted(relationships):
        identifier = "R" + hashlib.sha256(
            f"{relationship_type}\n{target}".encode("utf-8")
        ).hexdigest()[:16].upper()
        ET.SubElement(
            root,
            f"{{{UI_OWNER_RELATIONSHIPS_NAMESPACE}}}Relationship",
            {"Type": relationship_type, "Target": target, "Id": identifier},
        )
    ET.indent(root, space="  ")
    return ET.tostring(root, encoding="utf-8", xml_declaration=True)


def normalize_ui_owner_package(
    path: Path,
    *,
    package_id: str,
    version: str,
    dependencies: dict[str, str],
) -> None:
    """Rewrite one produced nupkg into Hub-compatible byte-stable ZIP bytes."""

    require_package_identity(
        path,
        package_id=package_id,
        version=version,
        dependencies=dependencies,
    )
    try:
        with ZipFile(path) as archive:
            names = archive.namelist()
            if len(names) != len(set(names)):
                raise VerificationError(
                    f"duplicate UI-owner package paths: {path.name}"
                )
            for name in names:
                pure = PurePosixPath(name)
                if pure.is_absolute() or "\\" in name or ".." in pure.parts:
                    raise VerificationError(
                        f"unsafe UI-owner package path: {path.name}"
                    )
            payloads = {name: archive.read(name) for name in names}
    except (BadZipFile, OSError) as exc:
        raise VerificationError(f"UI-owner package archive is invalid: {path.name}") from exc

    nuspec_names = [name for name in names if name.endswith(".nuspec")]
    core_paths = [
        name for name in names if UI_OWNER_CORE_PROPERTIES_RE.fullmatch(name)
    ]
    if (
        nuspec_names != [f"{package_id}.nuspec"]
        or len(core_paths) != 1
        or "_rels/.rels" not in payloads
    ):
        raise VerificationError(
            f"UI-owner package canonical inputs differ: {path.name}"
        )
    nuspec_before = payloads[nuspec_names[0]]
    payloads.pop(core_paths[0])
    core_bytes = _ui_owner_canonical_core_properties(package_id, version)
    core_path = (
        "package/services/metadata/core-properties/"
        f"{hashlib.sha256(core_bytes).hexdigest()[:32]}.psmdcp"
    )
    payloads[core_path] = core_bytes
    payloads["_rels/.rels"] = _ui_owner_canonical_relationships(
        package_id, core_path
    )

    handle, temporary = tempfile.mkstemp(prefix=f".{path.name}.", dir=path.parent)
    os.close(handle)
    temporary_path = Path(temporary)
    try:
        with ZipFile(temporary_path, "w", compression=ZIP_STORED) as archive:
            archive.comment = b""
            for name in sorted(payloads):
                info = ZipInfo(name, date_time=UI_OWNER_CANONICAL_ZIP_TIMESTAMP)
                info.compress_type = ZIP_STORED
                info.create_system = 3
                info.external_attr = UI_OWNER_CANONICAL_ZIP_EXTERNAL_ATTR
                info.extra = b""
                info.comment = b""
                archive.writestr(info, payloads[name])
        with temporary_path.open("rb") as stream:
            os.fsync(stream.fileno())
        os.replace(temporary_path, path)
    finally:
        if temporary_path.exists():
            temporary_path.unlink()

    require_package_identity(
        path,
        package_id=package_id,
        version=version,
        dependencies=dependencies,
    )
    try:
        with ZipFile(path) as archive:
            if archive.namelist() != sorted(archive.namelist()) or archive.comment:
                raise VerificationError(
                    f"UI-owner package canonical layout differs: {path.name}"
                )
            if archive.read(nuspec_names[0]) != nuspec_before:
                raise VerificationError(
                    f"UI-owner package nuspec changed during normalization: {path.name}"
                )
            for info in archive.infolist():
                if (
                    info.date_time != UI_OWNER_CANONICAL_ZIP_TIMESTAMP
                    or info.compress_type != ZIP_STORED
                    or info.create_system != 3
                    or info.external_attr != UI_OWNER_CANONICAL_ZIP_EXTERNAL_ATTR
                    or info.extra
                    or info.comment
                ):
                    raise VerificationError(
                        f"UI-owner package canonical metadata differs: {path.name}"
                    )
    except (BadZipFile, KeyError, OSError) as exc:
        raise VerificationError(
            f"UI-owner normalized package is invalid: {path.name}"
        ) from exc


def ui_owner_dependency_versions(package_id: str) -> dict[str, str]:
    if package_id == "Chummer.Campaign.Contracts":
        return {"Chummer.Engine.Contracts": CORE_RUNTIME_PACKAGE_VERSION}
    if package_id == "Chummer.Ui.Kit":
        return {}
    raise VerificationError(f"unknown UI-owner package target: {package_id}")


def write_ui_owner_restore_lock(package_id: str, feed: Path, target: Path) -> bytes | None:
    """Lock UI's Campaign repack to admitted Core bytes without editing Hub's lock.

    Hub's checked-in lock belongs to its historical source graph. This producer
    deliberately rebuilds Campaign against UI's newly admitted Core feed; the
    external restore lock is deterministically derived from that same feed.
    NuGet still runs locked, and both the original source and this lock are
    rechecked after packing. Ui.Kit's dependency-free recipe is unchanged.
    """
    if package_id == "Chummer.Ui.Kit":
        return None
    if package_id != "Chummer.Campaign.Contracts":
        raise VerificationError("unknown UI-owner restore lock target")
    _, name, digest, size = EXPECTED_CORE_RUNTIME_PACKAGES["Chummer.Engine.Contracts"]
    package = feed / name
    payload = secure_regular_file_bytes(package, label="UI-owner restore Core input")
    if len(payload) != size or hashlib.sha256(payload).hexdigest() != digest:
        raise VerificationError("UI-owner restore Core input differs from admitted authority")
    require_package_identity(package, package_id="Chummer.Engine.Contracts",
                             version=CORE_RUNTIME_PACKAGE_VERSION, dependencies={})
    lock_bytes = encoded_json({"version": 1, "dependencies": {"net10.0": {
        "Chummer.Engine.Contracts": {
            "type": "Direct", "requested": f"[{CORE_RUNTIME_PACKAGE_VERSION}, )",
            "resolved": CORE_RUNTIME_PACKAGE_VERSION,
            "contentHash": base64.b64encode(hashlib.sha512(payload).digest()).decode("ascii"),
        }
    }}})
    if not target.is_absolute() or target.parent.resolve(strict=True) != target.parent:
        raise VerificationError("UI-owner restore lock needs an explicit physical parent")
    require_owned_traversable_directory(target.parent, "UI-owner restore lock parent")
    descriptor = os.open(target, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
    with os.fdopen(descriptor, "wb") as output:
        output.write(lock_bytes)
        output.flush()
        os.fsync(output.fileno())
    return lock_bytes


def build_ui_owner_producer_lock(
    lock: dict[str, Any],
    *,
    recipe_commit: str,
    recipe_sha256: str,
) -> dict[str, Any]:
    if not COMMIT_RE.fullmatch(recipe_commit) or not SHA256_RE.fullmatch(
        recipe_sha256
    ):
        raise VerificationError("UI-owner producer recipe authority is not exact")
    return {
        "contract": UI_OWNER_PRODUCER_LOCK_CONTRACT,
        "dependencyAuthorityCacheKey": upstream_owner_package_cache_manifest(lock)[
            "cacheKey"
        ],
        "packageRecipeCommit": recipe_commit,
        "packageRecipePath": "scripts/ai/verify_fresh_checkout_package_plane.py",
        "packageRecipeSha256": recipe_sha256,
        "packages": [
            {
                "dependencies": ui_owner_dependency_versions(package["packageId"]),
                "fileName": package["fileName"],
                "packageId": package["packageId"],
                "version": package["version"],
            }
            for package in lock["packages"]
        ],
        "publicationAuthorized": False,
        "sdkArchiveSha512": lock["sdkArchive"]["sha512"],
        "sdkVersion": lock["sdkVersion"],
        "sources": [
            {
                "commit": source["commit"],
                "ownerDirectory": source["ownerDirectory"],
                "packageId": package_id,
                "project": source["project"],
                "projectSha256": source["projectSha256"],
                "repository": source["repository"],
                "sourceTree": source["sourceTree"],
            }
            for package_id, source in EXPECTED_UI_OWNER_SOURCES.items()
        ],
    }


def encoded_json(payload: dict[str, Any]) -> bytes:
    return (json.dumps(payload, indent=2, sort_keys=True) + "\n").encode("utf-8")


def ui_owner_feed_authority(
    *,
    inventory: dict[str, Any],
    receipt: dict[str, Any],
    rows: list[dict[str, Any]],
) -> dict[str, Any]:
    inventory_sha256 = hashlib.sha256(encoded_json(inventory)).hexdigest()
    receipt_sha256 = hashlib.sha256(encoded_json(receipt)).hexdigest()
    return {
        "dependencyAuthorityCacheKey": inventory["dependencyAuthorityCacheKey"],
        "inventoryContract": UI_OWNER_FEED_INVENTORY_CONTRACT,
        "inventoryFileName": "ui-owner-packages.inventory.json",
        "inventorySha256": inventory_sha256,
        "packageRecipeCommit": inventory["packageRecipeCommit"],
        "packageRecipeSha256": inventory["packageRecipeSha256"],
        "packages": rows,
        "producerLockFileName": "ui-owner-package-plane.lock.json",
        "producerLockPath": UI_OWNER_PRODUCER_LOCK_PATH,
        "producerLockSha256": inventory["producerLockSha256"],
        "receiptContract": UI_OWNER_FEED_RECEIPT_CONTRACT,
        "receiptFileName": "ui-owner-packages.receipt.json",
        "receiptSha256": receipt_sha256,
        "sdkVersion": inventory["sdkVersion"],
    }


def produce_ui_owner_packages(
    lock: dict[str, Any],
    *,
    repo_root: Path,
    owner_roots: dict[str, Path],
    sdk_root: Path,
    feed: Path,
    pack_config: Path,
    environment: dict[str, str],
    recipe_commit: str,
    producer_lock_sha256: str,
) -> tuple[dict[str, Any], dict[str, Any], list[dict[str, Any]]]:
    if not COMMIT_RE.fullmatch(recipe_commit):
        raise VerificationError("UI-owner package recipe commit is not exact")
    if not SHA256_RE.fullmatch(producer_lock_sha256):
        raise VerificationError("UI-owner producer lock digest is not exact")
    recipe_path = repo_root / "scripts/ai/verify_fresh_checkout_package_plane.py"
    recipe_sha256 = source_digest(recipe_path)
    upstream_manifest = upstream_owner_package_cache_manifest(lock)
    dependency_cache_key = upstream_manifest["cacheKey"]
    feed_before = directory_asset_inventory(feed)
    source_before: dict[str, tuple[str, str, str, str]] = {}
    rows: list[dict[str, Any]] = []
    for package in lock["packages"]:
        package_id = str(package["packageId"])
        target = EXPECTED_PACKAGES.get(package_id)
        source = EXPECTED_UI_OWNER_SOURCES.get(package_id)
        if target is None or source is None:
            raise VerificationError("UI-owner package target differs from the fixed set")
        if target != (
            package["ownerDirectory"],
            package["project"],
            package["fileName"],
            package["version"],
        ):
            raise VerificationError("UI-owner package target authority differs")
        owner_root = owner_roots[source["ownerDirectory"]]
        project = owner_root / source["project"]
        head = run(
            [str(TRUSTED_GIT), "rev-parse", "HEAD"],
            cwd=owner_root,
            environment=environment,
            capture=True,
        ).stdout.strip()
        tree = run(
            [str(TRUSTED_GIT), "rev-parse", "HEAD^{tree}"],
            cwd=owner_root,
            environment=environment,
            capture=True,
        ).stdout.strip()
        status = run(
            [str(TRUSTED_GIT), "status", "--porcelain"],
            cwd=owner_root,
            environment=environment,
            capture=True,
        ).stdout
        project_sha256 = source_digest(project)
        if (
            head != source["commit"]
            or tree != source["sourceTree"]
            or status
            or project_sha256 != source["projectSha256"]
        ):
            raise VerificationError(f"UI-owner source authority differs: {package_id}")
        source_before[package_id] = (head, tree, status, project_sha256)
        output = feed / package["fileName"]
        if output.exists() or output.is_symlink():
            raise VerificationError(f"UI-owner package output already exists: {output.name}")
        restore_lock_path = pack_config.parent / f"{package_id}.restore.lock.json"
        restore_lock_bytes = write_ui_owner_restore_lock(package_id, feed, restore_lock_path)
        restore_properties = [] if restore_lock_bytes is None else [
            f"-p:NuGetLockFilePath={restore_lock_path}",
            "-p:RestorePackagesWithLockFile=true",
            "-p:RestoreLockedMode=true",
        ]
        run(
            [
                str(sdk_root / "dotnet"),
                "pack",
                str(project),
                "-c",
                "Release",
                "-o",
                str(feed),
                f"-p:PackageVersion={package['version']}",
                f"-p:Version={package['version']}",
                f"-p:RepositoryCommit={source['commit']}",
                f"-p:SourceRevisionId={source['commit']}",
                f"-p:RepositoryUrl={source['repository']}",
                "-p:RepositoryBranch=",
                "-p:PublishRepositoryUrl=true",
                "-p:ContinuousIntegrationBuild=true",
                "-p:Deterministic=true",
                "-p:DeterministicSourcePaths=true",
                "-p:EmbedUntrackedSources=false",
                f"-p:PathMap={owner_root.resolve()}=/_/src/{source['ownerDirectory']}",
                "-p:UseSharedCompilation=false",
                f"-p:ChummerWorkspaceRoot={owner_roots[source['ownerDirectory']].parent}",
                "-p:ChummerUseLocalCompatibilityTree=false",
                "-p:ChummerLocalContractsProject=",
                f"-p:ChummerContractsPackageVersion={CANONICAL_ENGINE_CONTRACTS_VERSION}",
                f"-p:ChummerEngineContractsPackageVersion={CANONICAL_ENGINE_CONTRACTS_VERSION}",
                f"-p:ChummerCoreRuntimePackageVersion={CORE_RUNTIME_PACKAGE_VERSION}",
                f"-p:RestoreSources={feed}",
                "-p:RestoreAdditionalProjectSources=",
                f"-p:RestoreConfigFile={pack_config}",
                "-p:RestoreFallbackFolders=",
                "-p:RestoreIgnoreFailedSources=false",
                "-p:RuntimeIdentifiers=",
                *restore_properties,
                "-warnaserror:NU1603,NU1608",
                "--configfile",
                str(pack_config),
                "--disable-build-servers",
                "--nologo",
                "-v",
                "minimal",
            ],
            cwd=owner_root,
            environment=environment,
        )
        if restore_lock_bytes is not None and secure_regular_file_bytes(
            restore_lock_path, label="UI-owner restore lock"
        ) != restore_lock_bytes:
            raise VerificationError("UI-owner restore lock changed during locked pack")
        if not output.is_file() or output.is_symlink():
            raise VerificationError(f"UI-owner pack did not emit exact output: {output.name}")
        normalize_ui_owner_package(
            output,
            package_id=package_id,
            version=package["version"],
            dependencies=ui_owner_dependency_versions(package_id),
        )
        inventory = secure_regular_file_inventory(
            output,
            label="UI-owner package",
            receipt_path=package["fileName"],
            validate_nuget=True,
        )
        rows.append(
            {
                "commit": source["commit"],
                "fileName": package["fileName"],
                "ownerDirectory": source["ownerDirectory"],
                "packageId": package_id,
                "project": source["project"],
                "projectSha256": source["projectSha256"],
                "repository": source["repository"],
                "sha256": inventory["sha256"],
                "sizeBytes": inventory["sizeBytes"],
                "sourceTree": source["sourceTree"],
                "version": package["version"],
            }
        )
        current = (
            run(
                [str(TRUSTED_GIT), "rev-parse", "HEAD"],
                cwd=owner_root,
                environment=environment,
                capture=True,
            ).stdout.strip(),
            run(
                [str(TRUSTED_GIT), "rev-parse", "HEAD^{tree}"],
                cwd=owner_root,
                environment=environment,
                capture=True,
            ).stdout.strip(),
            run(
                [str(TRUSTED_GIT), "status", "--porcelain"],
                cwd=owner_root,
                environment=environment,
                capture=True,
            ).stdout,
            source_digest(project),
        )
        if current != source_before[package_id]:
            raise VerificationError(f"UI-owner source mutated during pack: {package_id}")
    additions = {row["fileName"] for row in rows}
    feed_after = directory_asset_inventory(feed)
    if {row["path"] for row in feed_after} != {
        *(row["path"] for row in feed_before),
        *additions,
    }:
        raise VerificationError("UI-owner producer emitted missing or unexpected files")
    for row in feed_before:
        if next((candidate for candidate in feed_after if candidate["path"] == row["path"]), None) != row:
            raise VerificationError("UI-owner producer changed dependency package bytes")
    inventory = {
        "contract": UI_OWNER_FEED_INVENTORY_CONTRACT,
        "dependencyAuthorityCacheKey": dependency_cache_key,
        "packageRecipeCommit": recipe_commit,
        "packageRecipeSha256": recipe_sha256,
        "producerLockSha256": producer_lock_sha256,
        "packages": [
            {
                "commit": row["commit"],
                "file_name": row["fileName"],
                "id": row["packageId"],
                "project": row["project"],
                "repository": row["repository"],
                "sha256": row["sha256"],
                "size_bytes": row["sizeBytes"],
                "source_tree": row["sourceTree"],
                "version": row["version"],
            }
            for row in rows
        ],
        "sdkVersion": EXPECTED_SDK_VERSION,
    }
    inventory_sha256 = hashlib.sha256(
        (json.dumps(inventory, indent=2, sort_keys=True) + "\n").encode("utf-8")
    ).hexdigest()
    receipt = {
        "contract": UI_OWNER_FEED_RECEIPT_CONTRACT,
        "dependencyAuthorityCacheKey": dependency_cache_key,
        "inventorySha256": inventory_sha256,
        "packageCount": len(rows),
        "packageRecipeCommit": recipe_commit,
        "packageRecipeSha256": recipe_sha256,
        "producerLockSha256": producer_lock_sha256,
        "packages": [
            {
                "commit": row["commit"],
                "fileName": row["fileName"],
                "packageId": row["packageId"],
                "sha256": row["sha256"],
                "sizeBytes": row["sizeBytes"],
                "version": row["version"],
            }
            for row in rows
        ],
        "publicationAuthorized": False,
        "sdkVersion": EXPECTED_SDK_VERSION,
        "status": "passed",
    }
    return inventory, receipt, rows


def expected_hub_inventory(lock: dict[str, Any]) -> dict[str, Any]:
    authority = lock["canonicalOwnerFeed"]
    return {
        "contract": authority["inventoryContract"],
        "package_plane_lock_sha256": authority["lockSha256"],
        "package_version": authority["packageVersion"],
        "packages": [
            {
                "id": package["packageId"],
                "version": package["version"],
                "repository": package["repository"],
                "commit": package["commit"],
                "project": package["project"],
                "file_name": package["fileName"],
                "sha256": package["sha256"],
                "size_bytes": package["sizeBytes"],
            }
            for package in authority["packages"]
        ],
    }


def expected_current_owner_contract_inventory(lock: dict[str, Any]) -> dict[str, Any]:
    authority = lock["currentOwnerContractFeed"]
    return {
        "contract": authority["inventoryContract"],
        "package_plane_lock_sha256": authority["lockSha256"],
        "package_version": authority["packageVersion"],
        "packages": [
            {
                "id": package["packageId"],
                "version": package["version"],
                "repository": package["repository"],
                "commit": package["commit"],
                "project": package["project"],
                "file_name": package["fileName"],
                "sha256": package["sha256"],
                "size_bytes": package["sizeBytes"],
            }
            for package in authority["packages"]
        ],
    }


def upstream_owner_package_cache_manifest(lock: dict[str, Any]) -> dict[str, Any]:
    core = lock["coreRuntimeFeed"]
    hub = lock["canonicalOwnerFeed"]
    legacy = lock["currentOwnerContractFeed"]
    authorities = {
        "coreRuntime": {
            "inventorySha256": core["inventorySha256"],
            "lockSha256": core["lockSha256"],
            "packageRecipeCommit": core["packageRecipeCommit"],
            "receiptSha256": core["receiptSha256"],
            "runtimeSourceCommit": core["runtimeSourceCommit"],
        },
        "hubCanonical": {
            "inventorySha256": hub["inventorySha256"],
            "lockSha256": hub["lockSha256"],
            "packageSourceCommits": sorted(
                {package["commit"] for package in hub["packages"]}
            ),
            "producerCommit": hub["producerCommit"],
            "receiptSha256": hub["receiptSha256"],
        },
        "legacyOwnerContracts": {
            "inventorySha256": legacy["inventorySha256"],
            "lockSha256": legacy["lockSha256"],
            "packageSourceCommits": sorted(
                {package["commit"] for package in legacy["packages"]}
            ),
            "producerCommit": legacy["producerCommit"],
            "producerSha256": legacy["producerSha256"],
        },
    }
    cache_key = hashlib.sha256(
        json.dumps(
            authorities,
            sort_keys=True,
            separators=(",", ":"),
        ).encode("utf-8")
    ).hexdigest()
    authority_artifacts = [
        {
            "fileName": "core-inventory.json",
            "sha256": core["inventorySha256"],
        },
        {"fileName": "core-lock.json", "sha256": core["lockSha256"]},
        {"fileName": "core-receipt.json", "sha256": core["receiptSha256"]},
        {
            "fileName": "hub-inventory.json",
            "sha256": hub["inventorySha256"],
        },
        {"fileName": "hub-lock.json", "sha256": hub["lockSha256"]},
        {"fileName": "hub-producer.py", "sha256": hub["producerSha256"]},
        {"fileName": "hub-receipt.json", "sha256": hub["receiptSha256"]},
        {
            "fileName": "legacy-inventory.json",
            "sha256": legacy["inventorySha256"],
        },
        {"fileName": "legacy-lock.json", "sha256": legacy["lockSha256"]},
        {
            "fileName": "legacy-producer.py",
            "sha256": legacy["producerSha256"],
        },
    ]
    packages: list[dict[str, Any]] = []
    for plane, rows in (
        ("core-runtime", core["packages"]),
        ("hub-canonical", hub["packages"]),
        ("legacy-owner-contracts", legacy["packages"]),
    ):
        packages.extend(
            {
                "commit": package["commit"],
                "fileName": package["fileName"],
                "packageId": package["packageId"],
                "plane": plane,
                "repository": package["repository"],
                "sha256": package["sha256"],
                "sizeBytes": package["sizeBytes"],
                "version": package["version"],
            }
            for package in rows
        )
    return {
        "authorities": authorities,
        "authorityArtifacts": authority_artifacts,
        "cacheKey": cache_key,
        "contract": OWNER_PACKAGE_CACHE_CONTRACT,
        "packages": packages,
    }


def expected_ui_owner_inventory(lock: dict[str, Any]) -> dict[str, Any]:
    authority = lock["uiOwnerFeed"]
    return {
        "contract": authority["inventoryContract"],
        "dependencyAuthorityCacheKey": authority["dependencyAuthorityCacheKey"],
        "packageRecipeCommit": authority["packageRecipeCommit"],
        "packageRecipeSha256": authority["packageRecipeSha256"],
        "producerLockSha256": authority["producerLockSha256"],
        "packages": [
            {
                "commit": package["commit"],
                "file_name": package["fileName"],
                "id": package["packageId"],
                "project": package["project"],
                "repository": package["repository"],
                "sha256": package["sha256"],
                "size_bytes": package["sizeBytes"],
                "source_tree": package["sourceTree"],
                "version": package["version"],
            }
            for package in authority["packages"]
        ],
        "sdkVersion": authority["sdkVersion"],
    }


def expected_ui_owner_receipt(lock: dict[str, Any]) -> dict[str, Any]:
    authority = lock["uiOwnerFeed"]
    return {
        "contract": authority["receiptContract"],
        "dependencyAuthorityCacheKey": authority["dependencyAuthorityCacheKey"],
        "inventorySha256": authority["inventorySha256"],
        "packageCount": len(authority["packages"]),
        "packageRecipeCommit": authority["packageRecipeCommit"],
        "packageRecipeSha256": authority["packageRecipeSha256"],
        "producerLockSha256": authority["producerLockSha256"],
        "packages": [
            {
                "commit": package["commit"],
                "fileName": package["fileName"],
                "packageId": package["packageId"],
                "sha256": package["sha256"],
                "sizeBytes": package["sizeBytes"],
                "version": package["version"],
            }
            for package in authority["packages"]
        ],
        "publicationAuthorized": False,
        "sdkVersion": authority["sdkVersion"],
        "status": "passed",
    }


def owner_package_cache_manifest(lock: dict[str, Any]) -> dict[str, Any]:
    manifest = upstream_owner_package_cache_manifest(lock)
    authority = lock.get("uiOwnerFeed")
    if not isinstance(authority, dict):
        raise VerificationError("UI-owner feed authority is required for the 18-package cache")
    authorities = dict(manifest["authorities"])
    authorities["uiOwner"] = {
        "dependencyAuthorityCacheKey": authority["dependencyAuthorityCacheKey"],
        "inventorySha256": authority["inventorySha256"],
        "packageRecipeCommit": authority["packageRecipeCommit"],
        "packageRecipeSha256": authority["packageRecipeSha256"],
        "producerLockSha256": authority["producerLockSha256"],
        "packageSourceCommits": sorted(
            {package["commit"] for package in authority["packages"]}
        ),
        "packages": [
            {
                "commit": package["commit"],
                "fileName": package["fileName"],
                "packageId": package["packageId"],
                "sha256": package["sha256"],
                "sizeBytes": package["sizeBytes"],
                "version": package["version"],
            }
            for package in authority["packages"]
        ],
        "receiptSha256": authority["receiptSha256"],
    }
    authority_artifacts = [
        *manifest["authorityArtifacts"],
        {
            "fileName": authority["inventoryFileName"],
            "sha256": authority["inventorySha256"],
        },
        {
            "fileName": authority["receiptFileName"],
            "sha256": authority["receiptSha256"],
        },
        {
            "fileName": authority["producerLockFileName"],
            "sha256": authority["producerLockSha256"],
        },
    ]
    packages = [
        *manifest["packages"],
        *(
            {
                "commit": package["commit"],
                "fileName": package["fileName"],
                "packageId": package["packageId"],
                "plane": "ui-owner",
                "repository": package["repository"],
                "sha256": package["sha256"],
                "sizeBytes": package["sizeBytes"],
                "version": package["version"],
            }
            for package in authority["packages"]
        ),
    ]
    cache_key = hashlib.sha256(
        json.dumps(authorities, sort_keys=True, separators=(",", ":")).encode(
            "utf-8"
        )
    ).hexdigest()
    return {
        **manifest,
        "authorities": authorities,
        "authorityArtifacts": authority_artifacts,
        "cacheKey": cache_key,
        "packages": packages,
    }


def owner_feed_binding_receipts(lock: dict[str, Any]) -> dict[str, Any]:
    hub = lock["canonicalOwnerFeed"]
    core = lock["coreRuntimeFeed"]
    receipts = {
        "canonicalOwnerFeed": {
            "inventoryContract": hub["inventoryContract"],
            "inventorySha256": hub["inventorySha256"],
            "lockContract": hub["lockContract"],
            "lockSha256": hub["lockSha256"],
            "producerCommit": hub["producerCommit"],
            "producerRepository": hub["producerRepository"],
            "packageCount": len(hub["packages"]),
            "packages": [
                {
                    "fileName": row["fileName"],
                    "sha256": row["sha256"],
                    "sizeBytes": row["sizeBytes"],
                }
                for row in hub["packages"]
            ],
            "producerPath": hub["producerPath"],
            "producerSha256": hub["producerSha256"],
            "projectLockFilesEnforced": True,
            "receiptContract": hub["receiptContract"],
            "receiptSha256": hub["receiptSha256"],
            "status": "passed",
        },
        "coreRuntimeFeed": {
            "inventoryContract": core["inventoryContract"],
            "inventorySha256": core["inventorySha256"],
            "lockContract": core["lockContract"],
            "lockSha256": core["lockSha256"],
            "packageCount": len(core["packages"]),
            "packageRecipeCommit": core["packageRecipeCommit"],
            "packages": [
                {
                    "fileName": row["fileName"],
                    "sha256": row["sha256"],
                    "sizeBytes": row["sizeBytes"],
                }
                for row in core["packages"]
            ],
            "receiptContract": core["receiptContract"],
            "receiptSha256": core["receiptSha256"],
            "runtimeSourceCommit": core["runtimeSourceCommit"],
            "selectedForCanonicalFullFeed": True,
            "status": "passed",
        },
    }
    ui_owner = lock.get("uiOwnerFeed")
    if isinstance(ui_owner, dict):
        receipts["uiOwnerFeed"] = {
            "dependencyAuthorityCacheKey": ui_owner[
                "dependencyAuthorityCacheKey"
            ],
            "inventoryContract": ui_owner["inventoryContract"],
            "inventorySha256": ui_owner["inventorySha256"],
            "packageCount": len(ui_owner["packages"]),
            "packageRecipeCommit": ui_owner["packageRecipeCommit"],
            "packageRecipeSha256": ui_owner["packageRecipeSha256"],
            "producerLockSha256": ui_owner["producerLockSha256"],
            "packages": [
                {
                    "fileName": row["fileName"],
                    "sha256": row["sha256"],
                    "sizeBytes": row["sizeBytes"],
                }
                for row in ui_owner["packages"]
            ],
            "receiptContract": ui_owner["receiptContract"],
            "receiptSha256": ui_owner["receiptSha256"],
            "sdkVersion": ui_owner["sdkVersion"],
            "status": "passed",
        }
    return receipts


def import_owner_package_artifact_cache(
    lock: dict[str, Any],
    cache: Path,
    destination_feed: Path,
) -> tuple[dict[str, Any], dict[str, Any], dict[str, Any]]:
    if not cache.is_absolute() or cache.is_symlink() or not cache.is_dir():
        raise VerificationError(
            "owner package cache must be an absolute non-symlink directory"
        )
    if cache.resolve(strict=True) != cache:
        raise VerificationError("owner package cache path must already be physical")
    require_owned_traversable_directory(cache, "owner package cache")
    if {entry.name for entry in cache.iterdir()} != {
        "authority",
        "owner-package-cache.json",
        "packages",
    }:
        raise VerificationError("owner package cache contains missing or extra entries")
    authority_root = cache / "authority"
    package_root = cache / "packages"
    require_owned_traversable_directory(authority_root, "owner cache authority")
    require_owned_traversable_directory(package_root, "owner cache packages")

    # Only the warm producer deliberately removes uiOwnerFeed from its
    # already validated input. A sealed consumer must authenticate both
    # UI packages as well. Never let a flag or cache contents choose the scope.
    upstream_only = "uiOwnerFeed" not in lock
    expected_manifest = (
        upstream_owner_package_cache_manifest(lock)
        if upstream_only
        else owner_package_cache_manifest(lock)
    )
    manifest_path = cache / "owner-package-cache.json"
    manifest_inventory = secure_regular_file_inventory(
        manifest_path,
        label="owner package cache manifest",
        receipt_path="owner-package-cache.json",
    )
    if load_json(manifest_path) != expected_manifest:
        raise VerificationError("owner package cache manifest authority differs")

    authority_by_name = {
        row["fileName"]: row for row in expected_manifest["authorityArtifacts"]
    }
    authority_entries = list(authority_root.iterdir())
    if {entry.name for entry in authority_entries} != set(authority_by_name):
        raise VerificationError(
            "owner package cache authority contains missing or extra entries"
        )
    authority_inventory: list[dict[str, Any]] = []
    for entry in authority_entries:
        row = secure_regular_file_inventory(
            entry,
            label="owner package cache authority artifact",
            receipt_path=f"authority/{entry.name}",
        )
        if row["sha256"] != authority_by_name[entry.name]["sha256"]:
            raise VerificationError(
                f"owner package cache authority artifact differs: {entry.name}"
            )
        authority_inventory.append(row)

    if load_json(authority_root / "hub-inventory.json") != expected_hub_inventory(lock):
        raise VerificationError("cached Hub inventory payload differs from authority")
    if load_json(
        authority_root / "legacy-inventory.json"
    ) != expected_current_owner_contract_inventory(lock):
        raise VerificationError("cached legacy inventory payload differs from authority")
    hub_receipt = load_json(authority_root / "hub-receipt.json")
    hub = lock["canonicalOwnerFeed"]
    if (
        hub_receipt.get("contract") != hub["receiptContract"]
        or hub_receipt.get("status") != "pass"
        or hub_receipt.get("hub_commit") != hub["producerCommit"]
        or hub_receipt.get("package_plane_lock_sha256") != hub["lockSha256"]
        or hub_receipt.get("package_inventory_sha256") != hub["inventorySha256"]
        or hub_receipt.get("package_version") != hub["packageVersion"]
    ):
        raise VerificationError("cached Hub sealed receipt authority differs")
    ui_owner = lock.get("uiOwnerFeed")
    if isinstance(ui_owner, dict):
        if load_json(
            authority_root / ui_owner["producerLockFileName"]
        ) != build_ui_owner_producer_lock(
            lock,
            recipe_commit=ui_owner["packageRecipeCommit"],
            recipe_sha256=ui_owner["packageRecipeSha256"],
        ):
            raise VerificationError(
                "cached UI-owner producer lock differs from authority"
            )
        if load_json(
            authority_root / ui_owner["inventoryFileName"]
        ) != expected_ui_owner_inventory(lock):
            raise VerificationError(
                "cached UI-owner inventory payload differs from authority"
            )
        if load_json(
            authority_root / ui_owner["receiptFileName"]
        ) != expected_ui_owner_receipt(lock):
            raise VerificationError(
                "cached UI-owner receipt payload differs from authority"
            )

    packages_by_name = {
        row["fileName"]: row for row in expected_manifest["packages"]
    }
    package_entries = list(package_root.iterdir())
    if {entry.name for entry in package_entries} != set(packages_by_name):
        raise VerificationError(
            "owner package cache packages contain missing or extra entries"
        )
    package_inventory_rows: list[dict[str, Any]] = []
    for entry in package_entries:
        expected = packages_by_name[entry.name]
        row = secure_regular_file_inventory(
            entry,
            label="owner package cache package",
            receipt_path=f"packages/{entry.name}",
            validate_nuget=True,
        )
        if (
            row["sha256"] != expected["sha256"]
            or row["sizeBytes"] != expected["sizeBytes"]
        ):
            raise VerificationError(
                f"owner package cache package differs: {entry.name}"
            )
        if expected["plane"] == "ui-owner":
            require_package_identity(
                entry,
                package_id=expected["packageId"],
                version=expected["version"],
                dependencies=ui_owner_dependency_versions(expected["packageId"]),
            )
        package_inventory_rows.append(row)

    before = directory_asset_inventory(cache)
    for package in expected_manifest["packages"]:
        source = package_root / package["fileName"]
        target = destination_feed / package["fileName"]
        if target.exists() or target.is_symlink():
            raise VerificationError(
                f"cached owner package target already exists: {target.name}"
            )
        copy_regular_file_exact(source, target)
        if (
            target.stat().st_size != package["sizeBytes"]
            or sha256_file(target) != package["sha256"]
        ):
            target.unlink(missing_ok=True)
            raise VerificationError(f"cached owner package differs: {target.name}")
    if before != directory_asset_inventory(cache):
        raise VerificationError("owner package cache changed during import")

    receipts = owner_feed_binding_receipts(lock)
    current_receipt = current_owner_contract_feed_binding_receipt(lock)
    current_receipt.update(
        {
            "compatibilityPurpose": "exact-core-runtime-transitive-dependencies",
            "materializedFeedValidated": True,
            "selectedForCanonicalFullFeed": True,
            "status": "passed",
        }
    )
    cache_receipt = {
        "authorityArtifacts": sorted(
            authority_inventory, key=lambda row: row["path"]
        ),
        "cacheKey": expected_manifest["cacheKey"],
        "coldProducerFallbackOnCacheMiss": True,
        "contract": OWNER_PACKAGE_CACHE_CONTRACT,
        "importedByCopy": True,
        "manifest": manifest_inventory,
        "packageCount": len(package_inventory_rows),
        "packages": sorted(package_inventory_rows, key=lambda row: row["path"]),
        "sourcePath": str(cache),
        "status": "passed",
        "used": True,
    }
    return receipts, current_receipt, cache_receipt


def require_cold_producer_input(path: Path, label: str) -> dict[str, Any]:
    if not path.is_absolute() or path.is_symlink():
        raise VerificationError(f"{label} must be an absolute non-symlink file")
    try:
        physical = path.resolve(strict=True)
    except OSError as exc:
        raise VerificationError(f"{label} is unavailable") from exc
    if physical != path:
        raise VerificationError(f"{label} path must already be physical")
    return secure_regular_file_inventory(path, label=label)


def write_regular_bytes_exact(path: Path, content: bytes, label: str) -> None:
    if path.exists() or path.is_symlink():
        raise VerificationError(f"{label} target must start absent")
    descriptor = os.open(
        path,
        os.O_WRONLY | os.O_CREAT | os.O_EXCL | getattr(os, "O_NOFOLLOW", 0),
        0o600,
    )
    try:
        offset = 0
        while offset < len(content):
            written = os.write(descriptor, content[offset:])
            if written <= 0:
                raise VerificationError(f"{label} write was partial")
            offset += written
        os.fchmod(descriptor, 0o600)
        os.fsync(descriptor)
    except BaseException:
        os.close(descriptor)
        path.unlink(missing_ok=True)
        raise
    else:
        os.close(descriptor)
    inventory = secure_regular_file_inventory(path, label=label)
    if (
        inventory["sizeBytes"] != len(content)
        or inventory["sha256"] != hashlib.sha256(content).hexdigest()
    ):
        path.unlink(missing_ok=True)
        raise VerificationError(f"{label} output differs from exact input bytes")


def acquire_public_core_runtime_bundle(target: Path) -> None:
    """Fetch only the pinned public bytes; never delegate discovery to Hub."""
    acquire_exact_core_bundle(
        target,
        recipe=CORE_RUNTIME_RECIPE_COMMIT,
        digest=CORE_RUNTIME_PUBLIC_BUNDLE_SHA256,
        size=CORE_RUNTIME_PUBLIC_BUNDLE_SIZE_BYTES,
    )


def acquire_exact_core_bundle(target: Path, *, recipe: str, digest: str, size: int) -> None:
    """Download a bounded Core release selected by an authenticated owner lock."""
    if (
        not isinstance(recipe, str) or not re.fullmatch(r"[0-9a-f]{40}", recipe)
        or not isinstance(digest, str) or not SHA256_RE.fullmatch(digest)
        or type(size) is not int or not 0 < size <= 64 * 1024 * 1024
    ):
        raise VerificationError("public Core bundle identity is invalid")
    if (
        not target.is_absolute()
        or target.exists()
        or target.is_symlink()
        or target.parent.resolve(strict=True) != target.parent
    ):
        raise VerificationError("public Core bundle target must be absent and physical")
    request = urllib.request.Request(
        "https://github.com/ArchonMegalon/chummer6-core/releases/download/"
        f"core-runtime-package-plane-{recipe}/chummer-core-runtime-package-plane-{recipe}.zip",
        headers={"User-Agent": "chummer6-ui-fresh-package-plane/2"},
    )
    content = bytearray()
    with urllib.request.urlopen(request, timeout=30) as response:
        while chunk := response.read(min(128 * 1024, size + 1 - len(content))):
            content.extend(chunk)
            if len(content) > size:
                raise VerificationError("public Core bundle exceeds its exact size")
    if (
        len(content) != size
        or hashlib.sha256(content).hexdigest() != digest
    ):
        raise VerificationError("public Core bundle bytes differ from authority")
    write_regular_bytes_exact(target, bytes(content), "public Core runtime bundle")


def stage_hub_core_bundle(hub_root: Path, producer_lock: Path) -> Path:
    """Stage Hub's original Core input, not the UI consumer's newer runtime.

    The caller authenticates producer_lock against the pinned Hub digest first.
    Hub's own --core-runtime-bundle-input verifier authenticates every member.
    """
    authority = load_json(producer_lock)["core_runtime"]
    recipe = authority["package_recipe_commit"]
    bundle = authority["bundle"]
    expected_name = f"chummer-core-runtime-package-plane-{recipe}.zip"
    expected_url = (
        "https://github.com/ArchonMegalon/chummer6-core/releases/download/"
        f"core-runtime-package-plane-{recipe}/{expected_name}"
    )
    if bundle["file_name"] != expected_name or bundle["url"] != expected_url:
        raise VerificationError("Hub producer Core bundle location differs from authority")
    bundle_root = hub_root / "eng/core-runtime-bundle"
    require_owned_traversable_directory(bundle_root, "Hub Core input directory")
    manifest = bundle_root / "core-runtime-bundle-input.json"
    expected_manifest = encoded_json({"contract": "chummer-hub.core-runtime-bundle-input/v1", **bundle})
    if (
        bundle_root.resolve(strict=True) != bundle_root
        or {entry.name for entry in bundle_root.iterdir()} != {manifest.name}
        or secure_regular_file_bytes(manifest, label="Hub Core input manifest") != expected_manifest
    ):
        raise VerificationError("Hub producer Core input manifest or directory differs")
    acquire_exact_core_bundle(
        bundle_root / expected_name, recipe=recipe,
        digest=bundle["sha256"], size=bundle["size_bytes"],
    )
    return bundle_root / expected_name


def materialize_cold_core_runtime_bundle(
    lock: dict[str, Any],
    bundle: Path,
    core_feed: Path,
    authority_root: Path,
) -> dict[str, Any]:
    bundle_inventory = require_cold_producer_input(
        bundle, "cold Core runtime bundle"
    )
    if bundle_inventory["sizeBytes"] != CORE_RUNTIME_PUBLIC_BUNDLE_SIZE_BYTES:
        raise VerificationError("cold Core runtime bundle outer size differs")
    if bundle_inventory["sha256"] != CORE_RUNTIME_PUBLIC_BUNDLE_SHA256:
        raise VerificationError("cold Core runtime bundle outer digest differs")
    maximum_bundle_size = sum(
        row["sizeBytes"] for row in lock["coreRuntimeFeed"]["packages"]
    ) + 8 * 1024 * 1024
    if bundle_inventory["sizeBytes"] > maximum_bundle_size:
        raise VerificationError("cold Core runtime bundle exceeds its bounded size")
    bundle_bytes = secure_regular_file_bytes(
        bundle, label="cold Core runtime bundle"
    )
    if (
        len(bundle_bytes) != bundle_inventory["sizeBytes"]
        or hashlib.sha256(bundle_bytes).hexdigest()
        != bundle_inventory["sha256"]
    ):
        raise VerificationError(
            "cold Core runtime bundle consumed bytes differ from captured authority"
        )
    authority = lock["coreRuntimeFeed"]
    member_rows = {
        authority["inventoryFileName"]: (
            authority["inventorySha256"],
            authority_root / "core-inventory.json",
        ),
        authority["lockFileName"]: (
            authority["lockSha256"],
            authority_root / "core-lock.json",
        ),
        authority["receiptFileName"]: (
            authority["receiptSha256"],
            authority_root / "core-receipt.json",
        ),
        **{
            f"packages/{row['fileName']}": (
                row["sha256"],
                core_feed / row["fileName"],
            )
            for row in authority["packages"]
        },
    }
    try:
        with ZipFile(io.BytesIO(bundle_bytes)) as archive:
            if archive.comment:
                raise VerificationError("cold Core bundle ZIP comment is not canonical")
            infos = archive.infolist()
            names = [info.filename for info in infos]
            if names != sorted(member_rows) or len(names) != len(set(names)):
                raise VerificationError(
                    "cold Core bundle contains missing, duplicate, unordered, or extra members"
                )
            for info in infos:
                if (
                    info.is_dir()
                    or info.date_time != UI_OWNER_CANONICAL_ZIP_TIMESTAMP
                    or info.compress_type != ZIP_STORED
                    or info.create_system != 3
                    or info.create_version != 20
                    or info.extract_version != 20
                    or info.flag_bits != 0
                    or info.external_attr != UI_OWNER_CANONICAL_ZIP_EXTERNAL_ATTR
                    or info.extra
                    or info.comment
                ):
                    raise VerificationError(
                        f"cold Core bundle member metadata is not canonical: {info.filename}"
                    )
                content = archive.read(info)
                expected_digest, target = member_rows[info.filename]
                if hashlib.sha256(content).hexdigest() != expected_digest:
                    raise VerificationError(
                        f"cold Core bundle member differs from authority: {info.filename}"
                    )
                package = next(
                    (
                        row
                        for row in authority["packages"]
                        if f"packages/{row['fileName']}" == info.filename
                    ),
                    None,
                )
                if package is not None and len(content) != package["sizeBytes"]:
                    raise VerificationError(
                        f"cold Core bundle package size differs: {info.filename}"
                    )
                write_regular_bytes_exact(target, content, "cold Core bundle member")
    except BadZipFile as exc:
        raise VerificationError("cold Core runtime bundle is not a valid ZIP") from exc
    return bundle_inventory


def validate_cold_hub_receipt(
    lock: dict[str, Any], receipt_path: Path
) -> tuple[dict[str, Any], bytes]:
    inventory = require_cold_producer_input(
        receipt_path, "cold Hub package-plane receipt"
    )
    authority = lock["canonicalOwnerFeed"]
    if inventory["sha256"] != authority["receiptSha256"]:
        raise VerificationError("cold Hub receipt digest differs from authority")
    receipt_bytes = secure_regular_file_bytes(
        receipt_path, label="cold Hub package-plane receipt"
    )
    if (
        len(receipt_bytes) != inventory["sizeBytes"]
        or hashlib.sha256(receipt_bytes).hexdigest() != inventory["sha256"]
    ):
        raise VerificationError(
            "cold Hub receipt consumed bytes differ from captured authority"
        )
    try:
        receipt = json.loads(receipt_bytes)
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise VerificationError("cold Hub receipt is not valid JSON") from exc
    if (
        not isinstance(receipt, dict)
        or receipt.get("contract") != authority["receiptContract"]
        or receipt.get("status") != "pass"
        or receipt.get("hub_commit") != authority["producerCommit"]
        or receipt.get("package_plane_lock_sha256") != authority["lockSha256"]
        or receipt.get("package_inventory_sha256")
        != authority["inventorySha256"]
        or receipt.get("package_version") != authority["packageVersion"]
    ):
        raise VerificationError("cold Hub receipt payload differs from authority")
    return inventory, receipt_bytes


def cold_hub_contract_feed_inventory(
    lock: dict[str, Any], source: Path
) -> list[dict[str, Any]]:
    """Verify unchanged Hub contracts independently of the next Core consumer."""
    if not source.is_absolute() or source.resolve(strict=True) != source or source.is_symlink():
        raise VerificationError("cold Hub contract feed must be an exact physical directory")
    require_owned_traversable_directory(source, "cold Hub contract feed")
    authority = lock["canonicalOwnerFeed"]
    expected = {
        row["fileName"]: (row["sha256"], row["sizeBytes"])
        for row in authority["packages"]
    }
    expected[authority["inventoryFileName"]] = (authority["inventorySha256"], None)
    if {entry.name for entry in source.iterdir()} != set(expected):
        raise VerificationError("cold Hub contract feed has missing or extra entries")
    rows = []
    for name, (digest, size) in sorted(expected.items()):
        path = source / name
        metadata = path.lstat()
        if not stat.S_ISREG(metadata.st_mode) or (size is not None and metadata.st_size != size):
            raise VerificationError("cold Hub contract feed member size or kind differs")
        if size is None and metadata.st_size > 64 * 1024:
            raise VerificationError("cold Hub contract inventory exceeds its bound")
        observed = secure_regular_file_inventory(path, label="cold Hub contract", receipt_path=name)
        if observed["sha256"] != digest:
            raise VerificationError("cold Hub contract feed member digest differs")
        rows.append(observed)
    if load_json(source / authority["inventoryFileName"]) != expected_hub_inventory(lock):
        raise VerificationError("cold Hub contract inventory payload differs")
    return rows


def import_hub_canonical_feed(
    lock: dict[str, Any],
    hub_root: Path,
    sdk_root: Path,
    core_feed: Path,
    canonical_feed: Path,
    destination_feed: Path,
    environment: dict[str, str],
    *,
    preloaded_core_runtime: bool = False,
    prebuilt_hub_feed: Path | None = None,
) -> dict[str, Any]:
    authority = lock["canonicalOwnerFeed"]
    producer = hub_root / require_relative(authority["producerPath"], "Hub feed producer")
    producer_lock = hub_root / require_relative(authority["lockPath"], "Hub feed lock")
    for path, expected_digest, label in (
        (producer, authority["producerSha256"], "producer"),
        (producer_lock, authority["lockSha256"], "lock"),
    ):
        try:
            metadata = path.lstat()
        except OSError as exc:
            raise VerificationError(f"Hub canonical feed {label} is unavailable") from exc
        if path.is_symlink() or not stat.S_ISREG(metadata.st_mode):
            raise VerificationError(f"Hub canonical feed {label} is not a regular file")
        if sha256_file(path) != expected_digest:
            raise VerificationError(f"Hub canonical feed {label} differs from authority")
    if canonical_feed.exists() or canonical_feed.is_symlink():
        raise VerificationError("Hub canonical feed destination must start absent")
    if preloaded_core_runtime:
        if (
            not core_feed.is_absolute()
            or core_feed.is_symlink()
            or not core_feed.is_dir()
            or core_feed.resolve(strict=True) != core_feed
        ):
            raise VerificationError("preloaded Core runtime feed is not exact")
    elif core_feed.exists() or core_feed.is_symlink():
        raise VerificationError("Core runtime feed destination must start absent")

    if not preloaded_core_runtime:
        # This is the current UI runtime feed, independent of Hub's producer
        # dependencies. Never pass it to an unchanged older Hub build recipe.
        with tempfile.TemporaryDirectory(prefix="core-public-input-", dir=core_feed.parent) as name:
            temporary = Path(name)
            bundle = temporary / "core-runtime.zip"
            acquire_public_core_runtime_bundle(bundle)
            authority_root = temporary / "authority"
            authority_root.mkdir(mode=0o700)
            core_feed.mkdir(mode=0o700)
            materialize_cold_core_runtime_bundle(lock, bundle, core_feed, authority_root)

    command = [
        str(TRUSTED_PYTHON3),
        str(producer),
        "--repo-root",
        str(hub_root),
        "--lock",
        str(producer_lock),
        "--feed",
        str(canonical_feed),
        "--core-feed",
        str(core_feed),
        "--dotnet",
        str(sdk_root / "dotnet"),
    ]
    if prebuilt_hub_feed is None:
        staged_bundle = stage_hub_core_bundle(hub_root, producer_lock)
        staged_inventory = secure_regular_file_inventory(staged_bundle, label="staged Hub Core bundle")
        command[command.index("--core-feed") + 1] = str(
            core_feed.parent / "hub-producer-core-feed"
        )
        command.append("--core-runtime-bundle-input")
        try:
            run(command, cwd=hub_root, environment=environment)
        finally:
            # Campaign packing reuses this exact source checkout. Retire only
            # our authenticated temporary input; never ignore dirty sources.
            if secure_regular_file_inventory(staged_bundle, label="staged Hub Core bundle") != staged_inventory:
                raise VerificationError("staged Hub Core bundle changed during production")
            staged_bundle.unlink()
    else:
        # Reusing byte-identical contracts does not claim that Hub was rebuilt
        # or requalified against the next Core. Its original receipt remains.
        captured = cold_hub_contract_feed_inventory(lock, prebuilt_hub_feed)
        canonical_feed.mkdir(mode=0o700)
        for row in captured:
            copy_regular_file_exact(prebuilt_hub_feed / row["path"], canonical_feed / row["path"])
        if cold_hub_contract_feed_inventory(lock, prebuilt_hub_feed) != captured:
            raise VerificationError("cold Hub contracts changed during import")
    run(
        [
            str(TRUSTED_PYTHON3),
            str(producer),
            "--repo-root",
            str(hub_root),
            "--lock",
            str(producer_lock),
            "--feed",
            str(canonical_feed),
            "--validate-only",
        ],
        cwd=hub_root,
        environment=environment,
    )

    inventory_path = canonical_feed / authority["inventoryFileName"]
    try:
        inventory_metadata = inventory_path.lstat()
    except OSError as exc:
        raise VerificationError("Hub canonical feed inventory is unavailable") from exc
    if inventory_path.is_symlink() or not stat.S_ISREG(inventory_metadata.st_mode):
        raise VerificationError("Hub canonical feed inventory is not a regular file")
    if sha256_file(inventory_path) != authority["inventorySha256"]:
        raise VerificationError("Hub canonical feed inventory differs from authority")
    inventory = load_json(inventory_path)

    expected_rows = [
        {
            "id": canonical["packageId"],
            "version": canonical["version"],
            "repository": canonical["repository"],
            "commit": canonical["commit"],
            "project": canonical["project"],
            "file_name": canonical["fileName"],
            "sha256": canonical["sha256"],
            "size_bytes": canonical["sizeBytes"],
        }
        for canonical in authority["packages"]
    ]
    expected_inventory = {
        "contract": authority["inventoryContract"],
        "package_plane_lock_sha256": authority["lockSha256"],
        "package_version": authority["packageVersion"],
        "packages": expected_rows,
    }
    if inventory != expected_inventory:
        raise VerificationError("Hub canonical feed inventory payload differs from authority")

    expected_names = {
        authority["inventoryFileName"],
        *(row["fileName"] for row in authority["packages"]),
    }
    entries = list(canonical_feed.iterdir())
    if {entry.name for entry in entries} != expected_names:
        raise VerificationError("Hub canonical feed contains missing or unexpected entries")
    for entry in entries:
        metadata = entry.lstat()
        if entry.is_symlink() or not stat.S_ISREG(metadata.st_mode):
            raise VerificationError("Hub canonical feed contains a link or special entry")

    core_authority = lock["coreRuntimeFeed"]
    core_entries = list(core_feed.iterdir())
    expected_core_names = {row["fileName"] for row in core_authority["packages"]}
    if {entry.name for entry in core_entries} != expected_core_names:
        raise VerificationError("Core runtime feed contains missing or unexpected entries")
    for entry in core_entries:
        metadata = entry.lstat()
        if entry.is_symlink() or not stat.S_ISREG(metadata.st_mode):
            raise VerificationError("Core runtime feed contains a link or special entry")

    for source_feed, package in [
        *((canonical_feed, row) for row in authority["packages"]),
        *((core_feed, row) for row in core_authority["packages"]),
    ]:
        source = source_feed / package["fileName"]
        target = destination_feed / package["fileName"]
        if target.exists() or target.is_symlink():
            raise VerificationError(f"canonical package target already exists: {target.name}")
        source_descriptor = os.open(
            source,
            os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0),
        )
        try:
            target_descriptor = os.open(
                target,
                os.O_WRONLY | os.O_CREAT | os.O_EXCL | getattr(os, "O_NOFOLLOW", 0),
                0o600,
            )
        except BaseException:
            os.close(source_descriptor)
            raise
        try:
            with os.fdopen(source_descriptor, "rb") as input_stream, os.fdopen(
                target_descriptor, "wb"
            ) as output_stream:
                shutil.copyfileobj(input_stream, output_stream, length=1024 * 1024)
                output_stream.flush()
                os.fsync(output_stream.fileno())
        except BaseException:
            target.unlink(missing_ok=True)
            raise
        if (
            target.stat().st_size != package["sizeBytes"]
            or sha256_file(target) != package["sha256"]
        ):
            target.unlink(missing_ok=True)
            raise VerificationError(f"canonical package bytes differ: {target.name}")

    return {
        "canonicalOwnerFeed": {
            "inventoryContract": authority["inventoryContract"],
            "inventorySha256": authority["inventorySha256"],
            "lockContract": authority["lockContract"],
            "lockSha256": authority["lockSha256"],
            "producerCommit": authority["producerCommit"],
            "producerRepository": authority["producerRepository"],
            "packageCount": len(authority["packages"]),
            "packages": [
                {
                    "fileName": row["fileName"],
                    "sha256": row["sha256"],
                    "sizeBytes": row["sizeBytes"],
                }
                for row in authority["packages"]
            ],
            "producerPath": authority["producerPath"],
            "producerSha256": authority["producerSha256"],
            "projectLockFilesEnforced": True,
            "status": "passed",
        },
        "coreRuntimeFeed": {
            "inventoryContract": core_authority["inventoryContract"],
            "inventorySha256": core_authority["inventorySha256"],
            "lockContract": core_authority["lockContract"],
            "lockSha256": core_authority["lockSha256"],
            "packageCount": len(core_authority["packages"]),
            "packageRecipeCommit": core_authority["packageRecipeCommit"],
            "packages": [
                {
                    "fileName": row["fileName"],
                    "sha256": row["sha256"],
                    "sizeBytes": row["sizeBytes"],
                }
                for row in core_authority["packages"]
            ],
            "receiptContract": core_authority["receiptContract"],
            "receiptSha256": core_authority["receiptSha256"],
            "runtimeSourceCommit": core_authority["runtimeSourceCommit"],
            "selectedForCanonicalFullFeed": True,
            "status": "passed",
        },
    }


def current_owner_contract_feed_binding_receipt(
    lock: dict[str, Any],
) -> dict[str, Any]:
    authority = lock["currentOwnerContractFeed"]
    return {
        "inventoryContract": authority["inventoryContract"],
        "inventorySha256": authority["inventorySha256"],
        "lockContract": authority["lockContract"],
        "lockSha256": authority["lockSha256"],
        "materializedFeedValidated": False,
        "packageCount": len(authority["packages"]),
        "packageFeedInventorySha256": authority["packageFeedInventorySha256"],
        "packages": [
            {
                "fileName": package["fileName"],
                "sha256": package["sha256"],
                "sizeBytes": package["sizeBytes"],
            }
            for package in authority["packages"]
        ],
        "packageVersion": authority["packageVersion"],
        "producerCommit": authority["producerCommit"],
        "producerPath": authority["producerPath"],
        "producerRepository": authority["producerRepository"],
        "producerSha256": authority["producerSha256"],
        "selectedForCoreRuntimeCompatibility": authority[
            "selectedForCoreRuntimeCompatibility"
        ],
        "selectedForCanonicalFullFeed": False,
        "status": "bound_not_selected",
    }


def validate_materialized_current_owner_contract_feed(
    lock: dict[str, Any], feed: Path
) -> dict[str, Any]:
    authority = lock["currentOwnerContractFeed"]
    if not feed.is_absolute() or feed.is_symlink() or not feed.is_dir():
        raise VerificationError(
            "current owner-contract feed must be an absolute non-symlink directory"
        )
    if feed.resolve(strict=True) != feed:
        raise VerificationError(
            "current owner-contract feed must already be a physical canonical path"
        )

    inventory_path = feed / authority["inventoryFileName"]
    try:
        inventory_metadata = inventory_path.lstat()
    except OSError as exc:
        raise VerificationError(
            "current owner-contract feed inventory is unavailable"
        ) from exc
    if inventory_path.is_symlink() or not stat.S_ISREG(inventory_metadata.st_mode):
        raise VerificationError(
            "current owner-contract feed inventory is not a regular file"
        )
    if sha256_file(inventory_path) != authority["inventorySha256"]:
        raise VerificationError(
            "current owner-contract feed inventory differs from authority"
        )
    inventory = load_json(inventory_path)
    expected_inventory = {
        "contract": authority["inventoryContract"],
        "package_plane_lock_sha256": authority["lockSha256"],
        "package_version": authority["packageVersion"],
        "packages": [
            {
                "id": package["packageId"],
                "version": package["version"],
                "repository": package["repository"],
                "commit": package["commit"],
                "project": package["project"],
                "file_name": package["fileName"],
                "sha256": package["sha256"],
                "size_bytes": package["sizeBytes"],
            }
            for package in authority["packages"]
        ],
    }
    if inventory != expected_inventory:
        raise VerificationError(
            "current owner-contract feed inventory payload differs from authority"
        )

    expected_names = {
        authority["inventoryFileName"],
        *(package["fileName"] for package in authority["packages"]),
    }
    entries = list(feed.iterdir())
    if {entry.name for entry in entries} != expected_names:
        raise VerificationError(
            "current owner-contract feed contains missing or unexpected entries"
        )
    package_rows: list[dict[str, Any]] = []
    packages_by_name = {
        package["fileName"]: package for package in authority["packages"]
    }
    for entry in entries:
        metadata = entry.lstat()
        if entry.is_symlink() or not stat.S_ISREG(metadata.st_mode):
            raise VerificationError(
                "current owner-contract feed contains a link or special entry"
            )
        package = packages_by_name.get(entry.name)
        if package is None:
            continue
        actual_digest = sha256_file(entry)
        if metadata.st_size != package["sizeBytes"] or actual_digest != package["sha256"]:
            raise VerificationError(
                f"current owner-contract package differs from authority: {entry.name}"
            )
        package_rows.append(
            {
                "fileName": entry.name,
                "sha256": actual_digest,
                "sizeBytes": metadata.st_size,
            }
        )
    package_feed_sha256 = hashlib.sha256(
        json.dumps(
            sorted(package_rows, key=lambda row: row["fileName"]),
            sort_keys=True,
            separators=(",", ":"),
        ).encode("utf-8")
    ).hexdigest()
    if package_feed_sha256 != authority["packageFeedInventorySha256"]:
        raise VerificationError(
            "current owner-contract package feed inventory differs from authority"
        )

    receipt = current_owner_contract_feed_binding_receipt(lock)
    receipt.update(
        {
            "materializedFeedValidated": True,
            "packageFeedInventorySha256": package_feed_sha256,
            "packages": sorted(package_rows, key=lambda row: row["fileName"]),
            "status": "passed",
        }
    )
    return receipt


def cold_owner_contract_feed_inventory(
    lock: dict[str, Any], source: Path
) -> list[dict[str, Any]]:
    """Reuse exact legacy contracts without fetching historical source again."""
    if not source.is_absolute() or source.is_symlink() or source.resolve(strict=True) != source:
        raise VerificationError("cold owner-contract feed must be an exact physical directory")
    require_owned_traversable_directory(source, "cold owner-contract feed")
    inventory = source / lock["currentOwnerContractFeed"]["inventoryFileName"]
    metadata = inventory.lstat()
    if not stat.S_ISREG(metadata.st_mode) or metadata.st_size > 64 * 1024:
        raise VerificationError("cold owner-contract inventory kind or size differs")
    validate_materialized_current_owner_contract_feed(lock, source)
    return directory_asset_inventory(source)


def import_current_owner_contract_feed(
    lock: dict[str, Any],
    core_root: Path,
    sdk_root: Path,
    materialized_feed: Path,
    workspace: Path,
    package_root: Path,
    destination_feed: Path,
    environment: dict[str, str],
    *,
    prebuilt_owner_feed: Path | None = None,
) -> dict[str, Any]:
    authority = lock["currentOwnerContractFeed"]
    producer = core_root / require_relative(
        authority["producerPath"], "current owner-contract feed producer"
    )
    producer_lock = core_root / require_relative(
        authority["lockPath"], "current owner-contract feed lock"
    )
    for path, expected_digest, label in (
        (producer, authority["producerSha256"], "producer"),
        (producer_lock, authority["lockSha256"], "lock"),
    ):
        try:
            metadata = path.lstat()
        except OSError as exc:
            raise VerificationError(
                f"current owner-contract feed {label} is unavailable"
            ) from exc
        if path.is_symlink() or not stat.S_ISREG(metadata.st_mode):
            raise VerificationError(
                f"current owner-contract feed {label} is not a regular file"
            )
        if sha256_file(path) != expected_digest:
            raise VerificationError(
                f"current owner-contract feed {label} differs from authority"
            )
    for path, label in (
        (materialized_feed, "feed"),
        (workspace, "workspace"),
        (package_root, "package root"),
    ):
        if path.exists() or path.is_symlink():
            raise VerificationError(
                f"current owner-contract {label} destination must start absent"
            )

    command = [
        str(TRUSTED_PYTHON3),
        str(producer),
        "--repo-root",
        str(core_root),
        "--lock",
        str(producer_lock),
        "--feed",
        str(materialized_feed),
        "--workspace",
        str(workspace),
        "--package-root",
        str(package_root),
        "--dotnet",
        str(sdk_root / "dotnet"),
    ]
    reused_inventory = None
    if prebuilt_owner_feed is None:
        run(command, cwd=core_root, environment=environment)
    else:
        reused_inventory = cold_owner_contract_feed_inventory(lock, prebuilt_owner_feed)
        copy_inventory_tree(prebuilt_owner_feed, materialized_feed, reused_inventory)
    run(
        [
            str(TRUSTED_PYTHON3),
            str(producer),
            "--repo-root",
            str(core_root),
            "--lock",
            str(producer_lock),
            "--feed",
            str(materialized_feed),
            "--validate-only",
        ],
        cwd=core_root,
        environment=environment,
    )
    receipt = validate_materialized_current_owner_contract_feed(
        lock, materialized_feed
    )
    for package in authority["packages"]:
        source = materialized_feed / package["fileName"]
        target = destination_feed / package["fileName"]
        if target.exists() or target.is_symlink():
            raise VerificationError(
                f"current owner-contract package target already exists: {target.name}"
            )
        copy_regular_file_exact(source, target)
        if (
            target.stat().st_size != package["sizeBytes"]
            or sha256_file(target) != package["sha256"]
        ):
            target.unlink(missing_ok=True)
            raise VerificationError(
                f"current owner-contract package bytes differ: {target.name}"
            )
    receipt.update(
        {
            "compatibilityPurpose": "exact-core-runtime-transitive-dependencies",
            "selectedForCanonicalFullFeed": True,
            "status": "passed",
        }
    )
    if prebuilt_owner_feed is not None:
        if cold_owner_contract_feed_inventory(lock, prebuilt_owner_feed) != reused_inventory:
            raise VerificationError("cold owner contracts changed during import")
        receipt["reusedExactContractArtifacts"] = True
    return receipt


def exact_write_receipt(path: Path, payload: dict[str, Any]) -> tuple[int, int]:
    if not path.is_absolute():
        raise VerificationError("receipt output must be a new absolute path")
    path.parent.mkdir(parents=True, exist_ok=True)
    parent_metadata = path.parent.lstat()
    if (
        path.parent.is_symlink()
        or path.parent.resolve(strict=True) != path.parent
        or not stat.S_ISDIR(parent_metadata.st_mode)
        or parent_metadata.st_uid != os.geteuid()
        or stat.S_IMODE(parent_metadata.st_mode) & 0o022
    ):
        raise VerificationError("receipt parent is not a trusted physical directory")
    try:
        path.lstat()
    except FileNotFoundError:
        pass
    else:
        raise VerificationError("receipt output must be a new absolute path")
    encoded = (json.dumps(payload, indent=2, sort_keys=True) + "\n").encode("utf-8")
    descriptor, staging_name = tempfile.mkstemp(
        prefix=".chummer-receipt-",
        dir=path.parent,
    )
    staging = Path(staging_name)
    renamed = False
    output_identity: tuple[int, int] | None = None
    try:
        with os.fdopen(descriptor, "wb") as stream:
            os.fchmod(stream.fileno(), 0o600)
            stream.write(encoded)
            stream.flush()
            os.fsync(stream.fileno())
            metadata = os.fstat(stream.fileno())
            output_identity = (metadata.st_dev, metadata.st_ino)
        atomic_rename_noreplace(staging, path)
        renamed = True
        fsync_directory(path.parent)
        retained_metadata = path.lstat()
        if (
            output_identity is None
            or path.is_symlink()
            or not stat.S_ISREG(retained_metadata.st_mode)
            or retained_metadata.st_nlink != 1
            or (retained_metadata.st_dev, retained_metadata.st_ino)
            != output_identity
        ):
            raise VerificationError("receipt output changed after retention")
    except BaseException:
        if renamed and output_identity is not None:
            metadata = path.lstat()
            if (
                path.is_symlink()
                or not stat.S_ISREG(metadata.st_mode)
                or metadata.st_nlink != 1
                or (metadata.st_dev, metadata.st_ino) != output_identity
            ):
                raise VerificationError("failed receipt output could not be safely rolled back")
            path.unlink()
            fsync_directory(path.parent)
        raise
    finally:
        try:
            metadata = staging.lstat()
        except FileNotFoundError:
            pass
        else:
            if staging.is_symlink() or not stat.S_ISREG(metadata.st_mode):
                raise VerificationError("owned receipt staging changed during cleanup")
            staging.unlink()
    if output_identity is None:
        raise VerificationError("receipt output identity is unavailable")
    return output_identity


def rollback_retained_bundle(target: Path, identity: tuple[int, int]) -> None:
    metadata = target.lstat()
    if (
        target.is_symlink()
        or not stat.S_ISDIR(metadata.st_mode)
        or (metadata.st_dev, metadata.st_ino) != tuple(identity)
    ):
        raise VerificationError("retained bundle cannot be safely rolled back")
    parent = target.parent
    rollback = Path(tempfile.mkdtemp(prefix=".chummer-win-rollback-", dir=parent))
    rollback.rmdir()
    try:
        atomic_rename_noreplace(target, rollback)
        fsync_directory(parent)
        rollback_metadata = rollback.lstat()
        if (
            rollback.is_symlink()
            or not stat.S_ISDIR(rollback_metadata.st_mode)
            or (rollback_metadata.st_dev, rollback_metadata.st_ino) != tuple(identity)
        ):
            raise VerificationError("retained bundle rollback identity changed")
        shutil.rmtree(rollback)
        fsync_directory(parent)
    finally:
        if rollback.exists() and not rollback.is_symlink():
            shutil.rmtree(rollback)


def cleanup_pending_verification_temporary(args: argparse.Namespace) -> None:
    temporary = getattr(args, "_verification_temporary_path", None)
    identity = getattr(args, "_verification_temporary_identity", None)
    if temporary is None or identity is None:
        return
    try:
        temporary.lstat()
    except FileNotFoundError:
        pass
    else:
        remove_owned_staging_tree(temporary, tuple(identity))
    args._verification_temporary_path = None
    args._verification_temporary_identity = None


def rollback_pending_verification(args: argparse.Namespace) -> None:
    failures: list[BaseException] = []
    try:
        rollback_transition_lock_outputs(args)
    except BaseException as exc:
        failures.append(exc)
    owner_cache_identity = getattr(args, "_produced_owner_cache_identity", None)
    owner_cache_target = getattr(args, "produce_owner_package_cache_output", None)
    if owner_cache_identity is not None and owner_cache_target is not None:
        try:
            rollback_retained_bundle(owner_cache_target, tuple(owner_cache_identity))
            args._produced_owner_cache_identity = None
            args._produced_owner_cache_inventory = None
        except BaseException as exc:
            failures.append(exc)
    identity = getattr(args, "_retained_bundle_identity", None)
    target = getattr(args, "retain_windows_bundle_output", None)
    if identity is not None and target is not None:
        try:
            rollback_retained_bundle(target, tuple(identity))
            args._retained_bundle_identity = None
        except BaseException as exc:
            failures.append(exc)
    try:
        cleanup_pending_verification_temporary(args)
    except BaseException as exc:
        failures.append(exc)
    if failures:
        raise VerificationError(
            "verification rollback was incomplete: "
            + "; ".join(str(failure) for failure in failures)
        )


def commit_verification_receipt(args: argparse.Namespace, receipt: dict[str, Any]) -> None:
    opened_transition_outputs: tuple[
        tuple[Path, int, tuple[int, int], bytes], ...
    ] = ()
    opened_owner_cache: dict[str, Any] | None = None
    opened_receipt: tuple[Path, int, tuple[int, int], bytes] | None = None
    receipt_identity: tuple[int, int] | None = None
    receipt_bytes = (json.dumps(receipt, indent=2, sort_keys=True) + "\n").encode(
        "utf-8"
    )
    try:
        opened_transition_outputs = open_verified_transition_lock_outputs(args)
        opened_owner_cache = open_verified_owner_package_cache(args)
        validate_transition_receipt_bindings(args, receipt, opened_owner_cache)
        receipt_identity = exact_write_receipt(args.receipt_output, receipt)
        opened_receipt = open_verified_receipt_output(
            args.receipt_output,
            receipt_identity,
            receipt_bytes,
        )
        verify_joint_generation_outputs(
            opened_transition_outputs,
            opened_owner_cache,
            opened_receipt,
        )
    except BaseException as original_error:
        if opened_receipt is not None:
            os.close(opened_receipt[1])
            opened_receipt = None
        for _, descriptor, _, _ in opened_transition_outputs:
            os.close(descriptor)
        opened_transition_outputs = ()
        close_open_owner_package_cache(opened_owner_cache)
        opened_owner_cache = None
        receipt_rollback_error: BaseException | None = None
        if receipt_identity is not None:
            try:
                rollback_retained_file(args.receipt_output, receipt_identity)
            except BaseException as exc:
                receipt_rollback_error = exc
        try:
            rollback_pending_verification(args)
        except BaseException as rollback_error:
            raise VerificationError(
                f"verification receipt failed and retained-bundle rollback was unsafe: {rollback_error}"
            ) from original_error
        if receipt_rollback_error is not None:
            raise VerificationError(
                f"verification receipt failed and receipt rollback was unsafe: {receipt_rollback_error}"
            ) from original_error
        raise
    assert opened_receipt is not None
    os.close(opened_receipt[1])
    for _, descriptor, _, _ in opened_transition_outputs:
        os.close(descriptor)
    close_open_owner_package_cache(opened_owner_cache)
    args._retained_bundle_identity = None
    args._produced_owner_cache_identity = None
    args._produced_owner_cache_inventory = None
    args._transition_lock_output_identities = ()
    args._transition_lock_output_authorities = ()
    cleanup_pending_verification_temporary(args)


def produce_owner_package_cache(args: argparse.Namespace) -> dict[str, Any]:
    core_bundle = getattr(args, "cold_core_runtime_bundle", None)
    hub_receipt_path = getattr(args, "cold_hub_package_plane_receipt", None)
    hub_contract_feed = getattr(args, "cold_hub_contract_feed", None)
    owner_contract_feed = getattr(args, "cold_owner_contract_feed", None)
    cold_requested = core_bundle is not None or hub_receipt_path is not None
    if hub_contract_feed is not None and not cold_requested:
        raise VerificationError("prebuilt Hub contracts require exact cold inputs")
    if owner_contract_feed is not None and not cold_requested:
        raise VerificationError("prebuilt owner contracts require exact cold inputs")
    transition_requested = bool(
        getattr(args, "transition_from_sealed_preseal", False)
    )
    if transition_requested and not cold_requested:
        raise VerificationError(
            "sealed-next authority transition is cold-input only"
        )
    if args.owner_package_cache is not None and cold_requested:
        raise VerificationError(
            "targeted owner-package production must choose warm cache or cold inputs"
        )
    if cold_requested and (core_bundle is None or hub_receipt_path is None):
        raise VerificationError(
            "cold owner-package production requires both Core bundle and Hub receipt"
        )
    if args.owner_package_cache is None and not cold_requested:
        raise VerificationError(
            "targeted owner-package production requires an upstream cache or exact cold inputs"
        )
    producer_mode = "cold" if cold_requested else "warm-cache"
    output = args.produce_owner_package_cache_output
    if output is None:
        raise VerificationError("targeted owner-package output is missing")
    repo_root = args.repo_root.resolve()
    transition_output_targets = validate_transition_lock_output_targets(
        args,
        repo_root=repo_root,
        owner_cache_output=output,
    )
    parent, parent_device = validate_retained_bundle_target(output)
    validate_owner_cache_transaction_paths(
        repo_root,
        output,
        args.receipt_output,
    )
    head, canonical_lock_path, _, lock_inventory = capture_consumer_authority(
        repo_root, args.lock
    )
    previous_lock = load_json(canonical_lock_path)
    transition_receipt: dict[str, Any] | None = None
    previous_producer_lock_inventory: dict[str, Any] | None = None
    if transition_requested:
        transition_receipt = validate_sealed_next_transition(
            repo_root,
            head=head,
            lock_inventory=lock_inventory,
        )
        previous_producer_lock_path = repo_root / UI_OWNER_PRODUCER_LOCK_PATH
        previous_producer_lock_inventory = secure_regular_file_inventory(
            previous_producer_lock_path,
            label="previous sealed UI-owner producer lock",
            receipt_path=UI_OWNER_PRODUCER_LOCK_PATH,
        )
        previous_rows = {
            row["path"]: row
            for row in transition_receipt["canonicalSealedLocks"]
        }
        previous_owner_row = previous_rows[UI_OWNER_PRODUCER_LOCK_PATH]
        if (
            previous_owner_row["sha256"]
            != previous_producer_lock_inventory["sha256"]
            or previous_owner_row["sizeBytes"]
            != previous_producer_lock_inventory["sizeBytes"]
        ):
            raise VerificationError(
                "sealed-next transition previous producer lock binding differs"
            )
        lock = build_next_unsealed_authority_lock(repo_root, previous_lock)
    else:
        lock = previous_lock
        validate_lock(lock, allow_unsealed_ui_owner=True)
    upstream_lock = dict(lock)
    upstream_lock.pop("uiOwnerFeed", None)
    staging = Path(tempfile.mkdtemp(prefix=".ui-owner-cache-", dir=parent))
    staging_metadata = staging.lstat()
    staging_identity = (staging_metadata.st_dev, staging_metadata.st_ino)
    temporary = Path(tempfile.mkdtemp(prefix="chummer-ui-owner-producer-"))
    temporary_metadata = temporary.lstat()
    args._verification_temporary_path = temporary
    args._verification_temporary_identity = (
        temporary_metadata.st_dev,
        temporary_metadata.st_ino,
    )
    retained = False
    try:
        require_same_filesystem(parent_device, staging)
        feed = temporary / "feed"
        owners_root = temporary / "owners"
        caches = temporary / "caches"
        for path in (feed, owners_root, caches):
            path.mkdir(mode=0o700)
        cold_input_inventories: dict[str, Any] | None = None
        if args.owner_package_cache is not None:
            import_owner_package_artifact_cache(
                upstream_lock,
                args.owner_package_cache,
                feed,
            )
        sdk_root = args.sdk_root
        if sdk_root is None:
            sdk_root, sdk_archive_sha512 = acquire_sdk(
                lock["sdkArchive"], temporary / "private-dotnet-sdk"
            )
        else:
            if (
                not sdk_root.is_absolute()
                or sdk_root.is_symlink()
                or not sdk_root.is_dir()
                or sdk_root.resolve(strict=True) != sdk_root
            ):
                raise VerificationError("targeted producer SDK root is not exact")
            sdk_archive_sha512 = lock["sdkArchive"]["sha512"]
        environment = isolated_child_environment(
            caches,
            os.environ.copy(),
            trusted_dotnet_root=sdk_root,
        )
        environment["DOTNET_ROOT"] = str(sdk_root)
        require_exact_sdk(
            temporary,
            environment,
            lock["sdkVersion"],
            "targeted UI-owner package producer",
        )
        if cold_requested:
            for external_package in lock["externalPackages"]:
                acquire_external_package(external_package, feed)
            canonical_authority = lock["canonicalOwnerFeed"]
            canonical_producer_owner = {
                "commit": canonical_authority["producerCommit"],
                "directory": canonical_authority["producerDirectory"],
                "repository": canonical_authority["producerRepository"],
            }
            owner_rows = [*lock["owners"], canonical_producer_owner]
        else:
            owner_rows = [
                {
                    "commit": EXPECTED_UI_OWNER_SOURCES[package_id]["commit"],
                    "directory": EXPECTED_UI_OWNER_SOURCES[package_id]["ownerDirectory"],
                    "repository": EXPECTED_UI_OWNER_SOURCES[package_id]["repository"],
                }
                for package_id in EXPECTED_UI_OWNER_SOURCES
            ]
        if len({row["directory"] for row in owner_rows}) != len(owner_rows):
            raise VerificationError("UI-owner package sources are not distinct")
        owner_roots = {
            row["directory"]: acquire_owner(row, owners_root, environment,
                source_cache=getattr(args, "owner_source_cache", None))
            for row in owner_rows
        }
        for row in owner_rows:
            require_exact_sdk(
                owner_roots[row["directory"]],
                environment,
                lock["sdkVersion"],
                f"{row['directory']} targeted producer owner",
            )
        authority_root = staging / "authority"
        package_root = staging / "packages"
        if cold_requested:
            authority_root.mkdir(mode=0o700)
            package_root.mkdir(mode=0o700)
            core_runtime_feed = temporary / "core-runtime-feed"
            core_runtime_feed.mkdir(mode=0o700)
            hub_canonical_feed = temporary / "hub-canonical-feed"
            legacy_feed = temporary / "current-owner-contract-feed"
            legacy_workspace = temporary / "current-owner-contract-sources"
            legacy_package_root = temporary / "current-owner-contract-packages"
            core_input_inventory = materialize_cold_core_runtime_bundle(
                lock,
                core_bundle,
                core_runtime_feed,
                authority_root,
            )
            hub_input_inventory, hub_receipt_bytes = validate_cold_hub_receipt(
                lock, hub_receipt_path
            )
            hub_contract_inventory = (
                cold_hub_contract_feed_inventory(lock, hub_contract_feed)
                if hub_contract_feed is not None else None
            )
            owner_contract_inventory = (
                cold_owner_contract_feed_inventory(lock, owner_contract_feed)
                if owner_contract_feed is not None else None
            )
            import_hub_canonical_feed(
                lock,
                owner_roots[canonical_authority["producerDirectory"]],
                sdk_root,
                core_runtime_feed,
                hub_canonical_feed,
                feed,
                environment,
                preloaded_core_runtime=True,
                prebuilt_hub_feed=hub_contract_feed,
            )
            import_current_owner_contract_feed(
                lock,
                owner_roots["chummer-core-engine"],
                sdk_root,
                legacy_feed,
                legacy_workspace,
                legacy_package_root,
                feed,
                environment,
                prebuilt_owner_feed=owner_contract_feed,
            )
            hub_root = owner_roots[canonical_authority["producerDirectory"]]
            legacy_authority = lock["currentOwnerContractFeed"]
            core_root = owner_roots[legacy_authority["ownerDirectory"]]
            for source, target in (
                (
                    hub_canonical_feed / canonical_authority["inventoryFileName"],
                    authority_root / "hub-inventory.json",
                ),
                (
                    hub_root / canonical_authority["lockPath"],
                    authority_root / "hub-lock.json",
                ),
                (
                    hub_root / canonical_authority["producerPath"],
                    authority_root / "hub-producer.py",
                ),
                (
                    legacy_feed / legacy_authority["inventoryFileName"],
                    authority_root / "legacy-inventory.json",
                ),
                (
                    core_root / legacy_authority["lockPath"],
                    authority_root / "legacy-lock.json",
                ),
                (
                    core_root / legacy_authority["producerPath"],
                    authority_root / "legacy-producer.py",
                ),
            ):
                copy_regular_file_exact(source, target)
            write_regular_bytes_exact(
                authority_root / "hub-receipt.json",
                hub_receipt_bytes,
                "cold Hub receipt cache artifact",
            )
            for row in upstream_owner_package_cache_manifest(lock)["packages"]:
                copy_regular_file_exact(
                    feed / row["fileName"], package_root / row["fileName"]
                )
            cold_input_inventories = {
                "coreRuntimeBundle": core_input_inventory,
                "hubPackagePlaneReceipt": hub_input_inventory,
            }
            if hub_contract_inventory is not None:
                cold_input_inventories["reusedHubContracts"] = hub_contract_inventory
            if owner_contract_inventory is not None:
                cold_input_inventories["reusedOwnerContracts"] = owner_contract_inventory
        pack_config = temporary / "producer.NuGet.config"
        write_nuget_config(pack_config, feed)
        recipe_sha256 = source_digest(
            repo_root / "scripts/ai/verify_fresh_checkout_package_plane.py"
        )
        locked_authority = lock.get("uiOwnerFeed")
        recipe_commit = (
            head
            if transition_requested
            else (
                locked_authority["packageRecipeCommit"]
                if isinstance(locked_authority, dict)
                else head
            )
        )
        if (
            isinstance(locked_authority, dict)
            and recipe_sha256 != locked_authority["packageRecipeSha256"]
        ):
            raise VerificationError("UI-owner producer source differs from locked recipe")
        producer_lock = build_ui_owner_producer_lock(
            lock,
            recipe_commit=recipe_commit,
            recipe_sha256=recipe_sha256,
        )
        producer_lock_bytes = encoded_json(producer_lock)
        producer_lock_sha256 = hashlib.sha256(producer_lock_bytes).hexdigest()
        checked_in_producer_lock = repo_root / UI_OWNER_PRODUCER_LOCK_PATH
        if (
            not transition_requested
            and (checked_in_producer_lock.exists() or checked_in_producer_lock.is_symlink())
        ):
            if (
                checked_in_producer_lock.is_symlink()
                or secure_regular_file_bytes(
                    checked_in_producer_lock,
                    label="UI-owner producer lock",
                )
                != producer_lock_bytes
            ):
                raise VerificationError("UI-owner producer lock differs from recipe authority")
        inventory, producer_receipt, package_rows = produce_ui_owner_packages(
            lock,
            repo_root=repo_root,
            owner_roots=owner_roots,
            sdk_root=sdk_root,
            feed=feed,
            pack_config=pack_config,
            environment=environment,
            recipe_commit=recipe_commit,
            producer_lock_sha256=producer_lock_sha256,
        )
        authority = ui_owner_feed_authority(
            inventory=inventory,
            receipt=producer_receipt,
            rows=package_rows,
        )
        if locked_authority is not None and locked_authority != authority:
            raise VerificationError("UI-owner produced authority differs from lock")
        proposed_lock = build_proposed_sealed_authority_lock(
            lock,
            ui_owner_authority=authority,
            package_rows=package_rows,
            producer_lock_sha256=producer_lock_sha256,
        )
        proposed_lock_bytes = encoded_json(proposed_lock)
        proposed_lock_sha256 = hashlib.sha256(proposed_lock_bytes).hexdigest()
        if args.owner_package_cache is not None:
            copy_inventory_tree(
                args.owner_package_cache / "authority",
                authority_root,
                directory_asset_inventory(args.owner_package_cache / "authority"),
            )
            copy_inventory_tree(
                args.owner_package_cache / "packages",
                package_root,
                directory_asset_inventory(args.owner_package_cache / "packages"),
            )
        for row in package_rows:
            copy_regular_file_exact(
                feed / row["fileName"],
                package_root / row["fileName"],
            )
        exact_write_receipt(
            authority_root / authority["inventoryFileName"], inventory
        )
        exact_write_receipt(
            authority_root / authority["receiptFileName"], producer_receipt
        )
        exact_write_receipt(
            authority_root / authority["producerLockFileName"], producer_lock
        )
        cache_manifest = owner_package_cache_manifest(proposed_lock)
        exact_write_receipt(staging / "owner-package-cache.json", cache_manifest)
        if {path.name for path in staging.iterdir()} != {
            "authority",
            "owner-package-cache.json",
            "packages",
        }:
            raise VerificationError("produced owner-package cache shape is not exact")
        if len(list(package_root.iterdir())) != 18:
            raise VerificationError("produced owner-package cache is not exact 18 packages")
        validation_feed = temporary / "produced-cache-validation-feed"
        validation_feed.mkdir(mode=0o700)
        _, _, produced_cache_validation = import_owner_package_artifact_cache(
            proposed_lock,
            staging,
            validation_feed,
        )
        if produced_cache_validation["packageCount"] != 18:
            raise VerificationError("produced owner-package cache validation is incomplete")
        if cold_input_inventories is not None:
            if require_cold_producer_input(
                core_bundle, "cold Core runtime bundle"
            ) != cold_input_inventories["coreRuntimeBundle"]:
                raise VerificationError("cold Core runtime bundle changed during production")
            if require_cold_producer_input(
                hub_receipt_path, "cold Hub package-plane receipt"
            ) != cold_input_inventories["hubPackagePlaneReceipt"]:
                raise VerificationError("cold Hub receipt changed during production")
            if hub_contract_feed is not None and cold_hub_contract_feed_inventory(
                lock, hub_contract_feed
            ) != cold_input_inventories["reusedHubContracts"]:
                raise VerificationError("cold Hub contracts changed during production")
            if owner_contract_feed is not None and cold_owner_contract_feed_inventory(
                lock, owner_contract_feed
            ) != cold_input_inventories["reusedOwnerContracts"]:
                raise VerificationError("cold owner contracts changed during production")
        final_inventory = directory_asset_inventory(staging)
        retain_owner_package_cache_transaction(
            staging=staging,
            output=output,
            parent=parent,
            parent_device=parent_device,
            staging_identity=staging_identity,
            final_inventory=final_inventory,
            repo_root=repo_root,
            environment=environment,
            expected_commit=head,
        )
        retained = True
        args._produced_owner_cache_identity = staging_identity
        args._produced_owner_cache_inventory = copy.deepcopy(final_inventory)
        transition_output_rows: list[dict[str, Any]] | None = None
        if transition_requested:
            assert transition_output_targets is not None
            transition_output_rows = retain_transition_lock_outputs(
                args,
                validated_targets=transition_output_targets,
                canonical_bytes=proposed_lock_bytes,
                producer_bytes=producer_lock_bytes,
            )
        result = {
            "authority": False,
            "cacheKey": cache_manifest["cacheKey"],
            "contractName": (
                SEALED_NEXT_AUTHORITY_RECEIPT_CONTRACT
                if transition_requested
                else "chummer6-ui.owner-package-cache-production/v1"
            ),
            "dependencyPackageCount": 16,
            "inputMode": producer_mode,
            "ownerSourceAcquisition": "local-exact-cache" if getattr(args, "owner_source_cache", None) else "anonymous-fetch",
            "coldInputs": cold_input_inventories,
            "packageCount": 18,
            "packagePlaneLock": lock_inventory,
            "packageConsumerClaim": False,
            "proposedPackages": package_rows,
            "proposedCanonicalLock": proposed_lock,
            "proposedCanonicalLockSha256": proposed_lock_sha256,
            "proposedProducerLock": producer_lock,
            "proposedProducerLockSha256": producer_lock_sha256,
            "proposedUiOwnerFeed": authority,
            "publicationAuthorized": False,
            "releaseClaim": False,
            "jointlyVerifiedGeneration": True,
            "postReturnFilesystemImmutabilityClaim": False,
            "retainedCacheValidatedByConsumer": True,
            "sdkArchiveSha512": sdk_archive_sha512,
            "sdkVersion": lock["sdkVersion"],
            "status": "passed",
            "targetPath": str(output),
        }
        if transition_requested:
            assert transition_receipt is not None
            assert previous_producer_lock_inventory is not None
            assert transition_output_rows is not None
            result["sealedNextAuthorityTransition"] = {
                "coldOnly": True,
                "nextUnsealedLock": lock,
                "nextUnsealedLockSha256": hashlib.sha256(
                    encoded_json(lock)
                ).hexdigest(),
                "preseal": transition_receipt,
                "presealMarker": transition_receipt["presealMarker"],
                "previousCanonicalLock": lock_inventory,
                "previousProducerLock": previous_producer_lock_inventory,
                "proposedLockOutputs": transition_output_rows,
                "publishedPresealHead": head,
                "transitionOracle": SEALED_NEXT_AUTHORITY_ORACLE,
            }
        return result
    except BaseException as original_error:
        rollback_failures: list[BaseException] = []
        try:
            rollback_transition_lock_outputs(args)
        except BaseException as exc:
            rollback_failures.append(exc)
        if retained:
            try:
                rollback_retained_bundle(output, staging_identity)
                args._produced_owner_cache_identity = None
                args._produced_owner_cache_inventory = None
            except BaseException as exc:
                rollback_failures.append(exc)
        if rollback_failures:
            raise VerificationError(
                "owner-cache production failed and rollback was incomplete: "
                + "; ".join(str(failure) for failure in rollback_failures)
            ) from original_error
        raise
    finally:
        try:
            staging.lstat()
        except FileNotFoundError:
            pass
        else:
            remove_owned_staging_tree(staging, staging_identity)


def verify(args: argparse.Namespace) -> dict[str, Any]:
    repo_root = args.repo_root.resolve()
    (
        head,
        canonical_lock_path,
        captured_lock_bytes,
        captured_lock_inventory,
    ) = capture_consumer_authority(repo_root, args.lock)
    retained_windows_bundle_target = args.retain_windows_bundle_output
    if retained_windows_bundle_target is not None:
        validate_retained_bundle_target(retained_windows_bundle_target)
        try:
            retained_windows_bundle_target.relative_to(repo_root)
        except ValueError:
            pass
        else:
            raise VerificationError("retained bundle output must be outside the consumer checkout")
    lock = load_json(canonical_lock_path)
    validate_lock(lock)
    ui_owner_authority = lock["uiOwnerFeed"]
    ui_owner_producer_lock_path = repo_root / ui_owner_authority["producerLockPath"]
    ui_owner_producer_lock = load_json(ui_owner_producer_lock_path)
    require_ui_owner_recipe_authority(
        repo_root,
        sealed_commit=head,
        locked_recipe_commit=ui_owner_authority["packageRecipeCommit"],
        producer_lock_recipe_commit=ui_owner_producer_lock.get("packageRecipeCommit"),
    )
    split_preseal = load_split_preseal_verifier()
    try:
        split_preseal.validate_marker_seal_topology(
            repo_root,
            sealed_commit=head,
            locked_recipe_commit=ui_owner_authority["packageRecipeCommit"],
        )
    except split_preseal.PresealError as exc:
        raise VerificationError(f"split-preseal seal topology differs: {exc}") from exc
    if (
        ui_owner_producer_lock_path.is_symlink()
        or sha256_file(ui_owner_producer_lock_path)
        != ui_owner_authority["producerLockSha256"]
        or ui_owner_producer_lock
        != build_ui_owner_producer_lock(
            lock,
            recipe_commit=ui_owner_authority["packageRecipeCommit"],
            recipe_sha256=ui_owner_authority["packageRecipeSha256"],
        )
        or source_digest(
            repo_root / "scripts/ai/verify_fresh_checkout_package_plane.py"
        )
        != ui_owner_authority["packageRecipeSha256"]
    ):
        raise VerificationError("checked-in UI-owner producer authority differs")
    validate_test_compile_items(repo_root)
    source_rows = verify_source_files(repo_root, lock["consumer"]["sourceFiles"])

    with tempfile.TemporaryDirectory(prefix="chummer-ui-fresh-package-plane-") as temporary_name:
        temporary = Path(temporary_name)
        temporary_metadata = temporary.lstat()
        args._verification_temporary_path = temporary
        args._verification_temporary_identity = (
            temporary_metadata.st_dev,
            temporary_metadata.st_ino,
        )
        owners_root = temporary / "owners"
        feed = temporary / "feed"
        core_runtime_feed = temporary / "core-runtime-feed"
        current_owner_contract_feed = temporary / "current-owner-contract-feed"
        current_owner_contract_workspace = temporary / "current-owner-contract-sources"
        current_owner_contract_package_root = temporary / "current-owner-contract-packages"
        hub_canonical_feed = temporary / "hub-canonical-feed"
        caches = temporary / "caches"
        consumer_parent = temporary / "consumer-only"
        for path in (owners_root, feed, caches, consumer_parent):
            path.mkdir(mode=0o700)
        cached_feed_receipts: tuple[
            dict[str, Any], dict[str, Any], dict[str, Any]
        ] | None = None
        if args.owner_package_cache is not None:
            cached_feed_receipts = import_owner_package_artifact_cache(
                lock,
                args.owner_package_cache,
                feed,
            )
        sdk_root, sdk_archive_sha512 = acquire_sdk(
            lock["sdkArchive"], temporary / "private-dotnet-sdk"
        )
        sdk_parent = os.environ.copy()
        environment = isolated_child_environment(
            caches,
            sdk_parent,
            trusted_dotnet_root=sdk_root,
        )
        environment["DOTNET_ROOT"] = str(sdk_root)
        require_exact_sdk(temporary, environment, lock["sdkVersion"], "private composition")
        for external_package in lock["externalPackages"]:
            acquire_external_package(external_package, feed)
        pack_config = temporary / "pack.NuGet.config"
        write_nuget_config(pack_config, feed)
        canonical_authority = lock["canonicalOwnerFeed"]
        canonical_producer_owner = {
            "commit": canonical_authority["producerCommit"],
            "directory": canonical_authority["producerDirectory"],
            "repository": canonical_authority["producerRepository"],
        }
        owner_rows = [*lock["owners"], canonical_producer_owner]
        owner_roots = {
            owner["directory"]: acquire_owner(owner, owners_root, environment,
                source_cache=getattr(args, "owner_source_cache", None))
            for owner in owner_rows
        }
        owner_sdk_versions: dict[str, str] = {}
        for owner in owner_rows:
            owner_sdk_versions[owner["directory"]] = require_exact_sdk(
                owner_roots[owner["directory"]],
                environment,
                lock["sdkVersion"],
                f"{owner['directory']} owner",
            )
        if cached_feed_receipts is not None:
            (
                canonical_feed_receipts,
                current_owner_contract_feed_receipt,
                owner_package_cache_receipt,
            ) = cached_feed_receipts
        else:
            canonical_feed_receipts = import_hub_canonical_feed(
                lock,
                owner_roots[canonical_authority["producerDirectory"]],
                sdk_root,
                core_runtime_feed,
                hub_canonical_feed,
                feed,
                environment,
            )
            current_owner_contract_feed_receipt = import_current_owner_contract_feed(
                lock,
                owner_roots["chummer-core-engine"],
                sdk_root,
                current_owner_contract_feed,
                current_owner_contract_workspace,
                current_owner_contract_package_root,
                feed,
                environment,
            )
            ui_owner_authority = lock["uiOwnerFeed"]
            producer_lock_path = repo_root / ui_owner_authority["producerLockPath"]
            if (
                producer_lock_path.is_symlink()
                or sha256_file(producer_lock_path)
                != ui_owner_authority["producerLockSha256"]
                or load_json(producer_lock_path)
                != build_ui_owner_producer_lock(
                    lock,
                    recipe_commit=ui_owner_authority["packageRecipeCommit"],
                    recipe_sha256=ui_owner_authority["packageRecipeSha256"],
                )
                or source_digest(
                    repo_root / "scripts/ai/verify_fresh_checkout_package_plane.py"
                )
                != ui_owner_authority["packageRecipeSha256"]
            ):
                raise VerificationError("UI-owner cold producer recipe differs from authority")
            ui_inventory, ui_producer_receipt, ui_package_rows = (
                produce_ui_owner_packages(
                    lock,
                    repo_root=repo_root,
                    owner_roots=owner_roots,
                    sdk_root=sdk_root,
                    feed=feed,
                    pack_config=pack_config,
                    environment=environment,
                    recipe_commit=ui_owner_authority["packageRecipeCommit"],
                    producer_lock_sha256=ui_owner_authority[
                        "producerLockSha256"
                    ],
                )
            )
            if (
                ui_inventory != expected_ui_owner_inventory(lock)
                or ui_producer_receipt != expected_ui_owner_receipt(lock)
                or ui_package_rows != lock["packages"]
            ):
                raise VerificationError("UI-owner cold producer output differs from authority")
            canonical_feed_receipts["uiOwnerFeed"] = owner_feed_binding_receipts(
                lock
            )["uiOwnerFeed"]
            owner_package_cache_receipt = {
                "coldProducerFallbackOnCacheMiss": True,
                "contract": OWNER_PACKAGE_CACHE_CONTRACT,
                "status": "not_supplied",
                "used": False,
            }

        expected_names = {
            row["fileName"]
            for row in [
                *lock["externalPackages"],
                *lock["currentOwnerContractFeed"]["packages"],
                *lock["coreRuntimeFeed"]["packages"],
                *canonical_authority["packages"],
                *lock["packages"],
            ]
        }
        locked_package_sha256 = {
            row["fileName"]: row["sha256"] for row in lock["externalPackages"]
        }
        locked_package_sha256.update(
            {
                row["fileName"]: row["sha256"]
                for row in lock["canonicalOwnerFeed"]["packages"]
            }
        )
        locked_package_sha256.update(
            {
                row["fileName"]: row["sha256"]
                for row in lock["currentOwnerContractFeed"]["packages"]
            }
        )
        locked_package_sha256.update(
            {
                row["fileName"]: row["sha256"]
                for row in lock["coreRuntimeFeed"]["packages"]
            }
        )
        locked_package_sha256.update(
            {row["fileName"]: row["sha256"] for row in lock["packages"]}
        )
        before = package_inventory(feed, expected_names, locked_package_sha256)
        consumer = consumer_parent / "ui"
        cloned_lock_inventory = clone_exact_consumer(
            repo_root,
            consumer,
            consumer_parent,
            environment,
            head,
            captured_lock_bytes,
        )
        if cloned_lock_inventory != captured_lock_inventory:
            raise VerificationError("cloned consumer lock inventory differs from captured authority")
        if any((consumer_parent / name).exists() for name in owner_roots):
            raise VerificationError("consumer clone has an ambient sibling compatibility tree")
        validate_test_compile_items(consumer)
        verify_source_files(consumer, lock["consumer"]["sourceFiles"])
        consumer_config = temporary / "consumer.NuGet.config"
        write_nuget_config(consumer_config, feed)
        consumer_config_sha256 = sha256_file(consumer_config)
        feed_sha256 = inventory_sha256(before)
        consumer_cache_parent = caches / "consumer-package-invocations"
        if consumer_cache_parent.exists() or consumer_cache_parent.is_symlink():
            raise VerificationError("consumer package-cache parent was not fresh")
        consumer_cache_parent.mkdir(mode=0o700)
        environment.pop("NUGET_PACKAGES", None)
        environment.update(
            {
                "CHUMMER_ALLOW_STUB_PACKAGES": "0",
                "CHUMMER_PUBLISHED_FEED_ROOT": str(feed),
                "CHUMMER_PUBLISHED_FEED_SOURCES": str(feed),
                "CHUMMER_PUBLISHED_FEED_SHA256": feed_sha256,
                "CHUMMER_PUBLISHED_NUGET_CONFIG": str(consumer_config),
                "CHUMMER_PUBLISHED_NUGET_CONFIG_SHA256": consumer_config_sha256,
                "CHUMMER_STRICT_PACKAGE_CACHE_PARENT": str(consumer_cache_parent),
                "CHUMMER_USE_LOCAL_COMPATIBILITY_TREE": "0",
                "CHUMMER_VERIFY_MODE": "integration",
            }
        )
        build_executions: list[dict[str, str]] = []
        for build_project in lock["consumer"]["buildProjects"]:
            build_executions.append(
                {
                    "project": build_project,
                    "sdkVersion": require_exact_sdk(
                        consumer,
                        environment,
                        lock["sdkVersion"],
                        f"consumer build {build_project}",
                    ),
                }
            )
            run(
                [
                    str(TRUSTED_BASH),
                    "scripts/ai/with-package-plane.sh",
                    "build",
                    build_project,
                    "-c",
                    "Release",
                    "-warnaserror:NU1603,NU1608",
                    "--disable-build-servers",
                    "--nologo",
                    "-v",
                    "minimal",
                ],
                cwd=consumer,
                environment=environment,
            )
        test_executions: list[dict[str, Any]] = []
        core_content_root = owner_roots["chummer-core-engine"]
        semantic_source = owner_fetch_source(
            {"commit": lock["coreRuntimeFeed"]["runtimeSourceCommit"],
             "repository": lock["coreRuntimeFeed"]["repository"]},
            getattr(args, "owner_source_cache", None), environment)
        # The owner checkout is shallow at the recipe commit. Fetch the exact
        # semantic tree only to verify its data; no source ProjectReference.
        run([str(TRUSTED_GIT), "-c", "credential.helper=",
             "fetch", "--quiet", "--no-tags", "--depth=1", semantic_source,
             lock["coreRuntimeFeed"]["runtimeSourceCommit"]],
            cwd=core_content_root, environment=environment)
        for test_project in lock["consumer"]["testProjects"]:
            test_sdk_version = require_exact_sdk(
                consumer,
                environment,
                lock["sdkVersion"],
                f"consumer test {test_project}",
            )
            run(
                [
                    str(TRUSTED_BASH),
                    "scripts/ai/with-package-plane.sh",
                    "build",
                    test_project,
                    "-c",
                    "Release",
                    "-m:1",
                    "-p:BuildInParallel=false",
                    "-p:UseSharedCompilation=false",
                    "-p:WarningsAsErrors=NU1603%3BNU1608",
                    "--disable-build-servers",
                    "--nologo",
                    "-v",
                    "minimal",
                ],
                cwd=consumer,
                environment=environment,
            )
            full_test_assembly_path = consumer / PRODUCT_TEST_ASSEMBLY
            full_test_assembly = exact_product_test_assembly_inventory(
                consumer,
                full_test_assembly_path,
                label="full-suite product test assembly",
            )
            core_content = core_projection_content_inventory(
                core_content_root, lock["coreRuntimeFeed"], environment)
            full_test_execution = {
                "coreProjectionContent": core_content,
                "buildInParallel": False,
                "compileRunner": "serialized-package-plane-build",
                "disableBuildServers": True,
                "maxCpuCount": 1,
                "minimumExpectedTests": FULL_PRODUCT_TEST_MINIMUM_TESTS,
                "project": test_project,
                "runner": "direct-exact-assembly",
                "sdkVersion": test_sdk_version,
                "testAssembly": full_test_assembly,
                "useSharedCompilation": False,
            }
            run(
                [
                    str(sdk_root / "dotnet"),
                    str(full_test_assembly_path),
                    "--minimum-expected-tests",
                    str(FULL_PRODUCT_TEST_MINIMUM_TESTS),
                    "--test-parameter",
                    f"ChummerCoreContentRoot={core_content_root}",
                    "--no-progress",
                ],
                cwd=full_test_assembly_path.parent,
                environment=environment,
            )
            exact_product_test_assembly_inventory(
                consumer,
                full_test_assembly_path,
                expected=full_test_assembly,
                label="full-suite product test assembly",
            )
            if core_projection_content_inventory(
                core_content_root, lock["coreRuntimeFeed"], environment
            ) != core_content:
                raise VerificationError("Core projection content changed during product tests")
            test_executions.append(full_test_execution)
        focused_test_assembly_path = consumer / PRODUCT_TEST_ASSEMBLY
        focused_test_assembly = exact_product_test_assembly_inventory(
            consumer,
            focused_test_assembly_path,
            label="focused product test assembly",
        )

        def require_focused_test_inputs_unchanged(label: str) -> None:
            require_inventory_unchanged(
                before,
                package_inventory(feed, expected_names, locked_package_sha256),
            )
            require_exact_nuget_config_source(consumer_config, feed)
            require_clean_consumer_head(consumer, environment, head)
            current_assembly = exact_product_test_assembly_inventory(
                consumer,
                focused_test_assembly_path,
                label=label,
            )
            if current_assembly != focused_test_assembly:
                raise VerificationError(
                    "focused tests did not reuse the exact full-suite assembly"
                )

        focused_career_advance_execution = {
            "filter": FOCUSED_CAREER_ADVANCE_TEST_FILTER,
            "minimumExpectedTests": FOCUSED_CAREER_ADVANCE_MINIMUM_TESTS,
            "project": FOCUSED_CAREER_ADVANCE_TEST_PROJECT,
            "reuseFullSuiteBuild": True,
            "runner": "direct-exact-assembly",
            "sdkVersion": require_exact_sdk(
                consumer,
                environment,
                lock["sdkVersion"],
                "focused career advancement parity tests",
            ),
            "sourceFiles": FOCUSED_CAREER_ADVANCE_TEST_FILES.split("|"),
            "testAssembly": focused_test_assembly,
        }
        require_focused_test_inputs_unchanged("focused career test assembly")
        run(
            [
                str(sdk_root / "dotnet"),
                str(focused_test_assembly_path),
                "--filter",
                FOCUSED_CAREER_ADVANCE_TEST_FILTER,
                "--minimum-expected-tests",
                str(FOCUSED_CAREER_ADVANCE_MINIMUM_TESTS),
                "--no-progress",
            ],
            cwd=focused_test_assembly_path.parent,
            environment=environment,
        )
        require_focused_test_inputs_unchanged("focused career test assembly")
        focused_overview_execution = {
            "filter": FOCUSED_OVERVIEW_TEST_FILTER,
            "minimumExpectedTests": FOCUSED_OVERVIEW_MINIMUM_TESTS,
            "project": FOCUSED_OVERVIEW_TEST_PROJECT,
            "reuseFullSuiteBuild": True,
            "runner": "direct-exact-assembly",
            "sdkVersion": require_exact_sdk(
                consumer,
                environment,
                lock["sdkVersion"],
                "focused overview and creation activation regression tests",
            ),
            "sourceFiles": [FOCUSED_OVERVIEW_TEST_FILE, FOCUSED_OVERVIEW_OWNER_TEST_FILE],
            "testAssembly": focused_test_assembly,
        }
        require_focused_test_inputs_unchanged("focused overview test assembly")
        run(
            [
                str(sdk_root / "dotnet"),
                str(focused_test_assembly_path),
                "--filter",
                FOCUSED_OVERVIEW_TEST_FILTER,
                "--minimum-expected-tests",
                str(FOCUSED_OVERVIEW_MINIMUM_TESTS),
                "--no-progress",
            ],
            cwd=focused_test_assembly_path.parent,
            environment=environment,
        )
        require_focused_test_inputs_unchanged("focused overview test assembly")
        focused_continuation_content = core_projection_content_inventory(
            core_content_root, lock["coreRuntimeFeed"], environment
        )
        focused_continuation_execution = {
            "coreProjectionContent": focused_continuation_content,
            "filter": FOCUSED_CONTINUATION_TEST_FILTER,
            "minimumExpectedTests": FOCUSED_CONTINUATION_MINIMUM_TESTS,
            "project": FOCUSED_CONTINUATION_TEST_PROJECT,
            "reuseFullSuiteBuild": True,
            "runner": "direct-exact-assembly",
            "sdkVersion": require_exact_sdk(
                consumer,
                environment,
                lock["sdkVersion"],
                "focused owner-bound workspace continuation tests",
            ),
            "sourceFiles": [FOCUSED_CONTINUATION_TEST_FILE],
            "testAssembly": focused_test_assembly,
        }
        require_focused_test_inputs_unchanged("focused continuation test assembly")
        run(
            [
                str(sdk_root / "dotnet"),
                str(focused_test_assembly_path),
                "--filter",
                FOCUSED_CONTINUATION_TEST_FILTER,
                "--minimum-expected-tests",
                str(FOCUSED_CONTINUATION_MINIMUM_TESTS),
                "--test-parameter",
                f"ChummerCoreContentRoot={core_content_root}",
                "--no-progress",
            ],
            cwd=focused_test_assembly_path.parent,
            environment=environment,
        )
        require_focused_test_inputs_unchanged("focused continuation test assembly")
        if core_projection_content_inventory(
            core_content_root, lock["coreRuntimeFeed"], environment
        ) != focused_continuation_content:
            raise VerificationError("Core content changed during continuation tests")
        focused_owner_shell_content = core_projection_content_inventory(
            core_content_root, lock["coreRuntimeFeed"], environment
        )
        focused_owner_shell_execution = {
            "coreProjectionContent": focused_owner_shell_content,
            "filter": FOCUSED_OWNER_SHELL_TEST_FILTER,
            "minimumExpectedTests": FOCUSED_OWNER_SHELL_MINIMUM_TESTS,
            "project": FOCUSED_OWNER_SHELL_TEST_PROJECT,
            "reuseFullSuiteBuild": True,
            "runner": "direct-exact-assembly",
            "sdkVersion": require_exact_sdk(
                consumer, environment, lock["sdkVersion"], "focused original-owner shell tests"
            ),
            "sourceFiles": [FOCUSED_OWNER_SHELL_TEST_FILE],
            "testAssembly": focused_test_assembly,
        }
        require_focused_test_inputs_unchanged("focused owner shell test assembly")
        run(
            [
                str(sdk_root / "dotnet"),
                str(focused_test_assembly_path),
                "--filter",
                FOCUSED_OWNER_SHELL_TEST_FILTER,
                "--minimum-expected-tests",
                str(FOCUSED_OWNER_SHELL_MINIMUM_TESTS),
                "--test-parameter",
                f"ChummerCoreContentRoot={core_content_root}",
                "--no-progress",
            ],
            cwd=focused_test_assembly_path.parent,
            environment=environment,
        )
        require_focused_test_inputs_unchanged("focused owner shell test assembly")
        if core_projection_content_inventory(
            core_content_root, lock["coreRuntimeFeed"], environment
        ) != focused_owner_shell_content:
            raise VerificationError("Core content changed during owner shell tests")
        focused_existing_owner_executions = []
        for test_class, test_file, minimum_tests in FOCUSED_EXISTING_OWNER_REGRESSION_TESTS:
            focused_existing_owner_content = core_projection_content_inventory(
                core_content_root, lock["coreRuntimeFeed"], environment
            )
            test_filter = f"FullyQualifiedName~{test_class}"
            execution = {
                "coreProjectionContent": focused_existing_owner_content,
                "filter": test_filter,
                "minimumExpectedTests": minimum_tests,
                "project": FOCUSED_OWNER_SHELL_TEST_PROJECT,
                "reuseFullSuiteBuild": True,
                "runner": "direct-exact-assembly",
                "sdkVersion": require_exact_sdk(
                    consumer, environment, lock["sdkVersion"],
                    f"focused existing owner regression {test_class}",
                ),
                "sourceFiles": [test_file],
                "testAssembly": focused_test_assembly,
            }
            require_focused_test_inputs_unchanged("focused existing owner test assembly")
            run(
                [
                    str(sdk_root / "dotnet"),
                    str(focused_test_assembly_path),
                    "--filter",
                    test_filter,
                    "--minimum-expected-tests",
                    str(minimum_tests),
                    "--test-parameter",
                    f"ChummerCoreContentRoot={core_content_root}",
                    "--no-progress",
                ],
                cwd=focused_test_assembly_path.parent,
                environment=environment,
            )
            require_focused_test_inputs_unchanged("focused existing owner test assembly")
            if core_projection_content_inventory(
                core_content_root, lock["coreRuntimeFeed"], environment
            ) != focused_existing_owner_content:
                raise VerificationError(f"Core content changed during {test_class}")
            focused_existing_owner_executions.append(execution)
        after = package_inventory(feed, expected_names, locked_package_sha256)
        require_inventory_unchanged(before, after)
        require_clean_consumer_head(consumer, environment, head)
        receipt = {
            "buildProjects": lock["consumer"]["buildProjects"],
            "buildExecutions": build_executions,
            "canonicalOwnerFeed": canonical_feed_receipts["canonicalOwnerFeed"],
            "childExecutableAuthority": {
                "bash": str(TRUSTED_BASH),
                "git": str(TRUSTED_GIT),
                "path": environment["PATH"],
                "python3": str(TRUSTED_PYTHON3),
            },
            "consumerCommit": head,
            "consumerPackagePlaneLock": cloned_lock_inventory,
            "contractName": RECEIPT_CONTRACT,
            "contractVersion": 11,
            "generatedAt": datetime.now(UTC).replace(microsecond=0).isoformat().replace("+00:00", "Z"),
            "localCompatibilityTree": False,
            "mode": "integration",
            "currentOwnerContractFeed": current_owner_contract_feed_receipt,
            "coreRuntimeFeed": canonical_feed_receipts["coreRuntimeFeed"],
            "uiOwnerFeed": canonical_feed_receipts["uiOwnerFeed"],
            "ownerPackageArtifactCache": owner_package_cache_receipt,
            "creationInitialAuthorityTimingContract": {
                "budgetSeconds": CREATION_INITIAL_AUTHORITY_BUDGET_SECONDS,
                "measurementClaimed": False,
                "requiresHostedWallClockMeasurement": True,
                "structuralRegression": (
                    "Initial_creation_activation_attempt_bypasses_workspace_and_domain_reload_path"
                ),
            },
            "focusedCareerAdvanceTestExecution": focused_career_advance_execution,
            "focusedOverviewTestExecution": focused_overview_execution,
            "focusedContinuationTestExecution": focused_continuation_execution,
            "focusedOwnerShellTestExecution": focused_owner_shell_execution,
            "focusedExistingOwnerRegressionTestExecutions": focused_existing_owner_executions,
            "ownerSources": [
                {
                    "commit": owner["commit"],
                    "directory": owner["directory"],
                    "repository": owner["repository"],
                    "sdkVersion": owner_sdk_versions[owner["directory"]],
                }
                for owner in owner_rows
            ],
            "ownerSourceAcquisition": "local-exact-cache" if getattr(args, "owner_source_cache", None) else "anonymous-fetch",
            "packageCacheWasFresh": True,
            "packageInventory": before,
            "packageFeedInventorySha256": feed_sha256,
            "nugetConfigSha256": consumer_config_sha256,
            "packageSources": ["same-run-local-feed"],
            "sdkArchiveSha512": sdk_archive_sha512,
            "sdkVersion": lock["sdkVersion"],
            "sourceInventory": source_rows,
            "status": "passed",
            "stubPackagesAllowed": False,
            "testProjects": lock["consumer"]["testProjects"],
            "testExecutions": test_executions,
        }
        if retained_windows_bundle_target is not None:
            retained_windows_bundle_receipt = publish_and_retain_windows_bundle(
                retained_windows_bundle_target,
                consumer=consumer,
                core_content_root=core_content_root,
                consumer_commit=head,
                consumer_config=consumer_config,
                consumer_lock_inventory=cloned_lock_inventory,
                environment=environment,
                expected_feed_inventory=before,
                expected_names=expected_names,
                feed=feed,
                locked_package_sha256=locked_package_sha256,
                release_version=args.windows_release_version,
                release_channel=args.windows_release_channel,
            )
            args._retained_bundle_identity = retained_windows_bundle_receipt.pop(
                "_retainedBundleIdentity"
            )
            receipt["retainedWindowsBundle"] = retained_windows_bundle_receipt
        return receipt


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    repo_root = Path(__file__).resolve().parents[2]
    parser.add_argument("--repo-root", type=Path, default=repo_root)
    parser.add_argument("--lock", type=Path, default=repo_root / "config" / "package-plane.lock.json")
    parser.add_argument("--current-owner-contract-feed", type=Path)
    parser.add_argument("--owner-package-cache", type=Path)
    parser.add_argument("--owner-source-cache", type=Path,
                        help="Read-only local standalone checkouts keyed by exact commit; no network fallback")
    parser.add_argument("--produce-owner-package-cache-output", type=Path)
    parser.add_argument("--cold-core-runtime-bundle", type=Path)
    parser.add_argument("--cold-hub-package-plane-receipt", type=Path)
    parser.add_argument("--cold-hub-contract-feed", type=Path)
    parser.add_argument("--cold-owner-contract-feed", type=Path)
    parser.add_argument("--transition-from-sealed-preseal", action="store_true")
    parser.add_argument("--proposed-package-plane-lock-output", type=Path)
    parser.add_argument("--proposed-ui-owner-lock-output", type=Path)
    parser.add_argument("--sdk-root", type=Path)
    parser.add_argument(
        "--retain-windows-bundle-output",
        "--retained-bundle-output",
        dest="retain_windows_bundle_output",
        type=Path,
    )
    parser.add_argument("--windows-release-version")
    parser.add_argument("--windows-release-channel")
    parser.add_argument("--receipt-output", type=Path, required=True)
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    try:
        if not args.receipt_output.is_absolute():
            raise VerificationError("receipt output must be an absolute path")
        try:
            args.receipt_output.lstat()
        except FileNotFoundError:
            pass
        except OSError as exc:
            raise VerificationError("receipt output could not be inspected") from exc
        else:
            raise VerificationError("receipt output must be absent")
        if (
            args.current_owner_contract_feed is not None
            and args.retain_windows_bundle_output is not None
        ):
            raise VerificationError(
                "retained Windows bundle output requires the full strict verification transaction"
            )
        if (
            args.current_owner_contract_feed is not None
            and args.owner_package_cache is not None
        ):
            raise VerificationError(
                "current owner-contract validation cannot import an owner package cache"
            )
        if args.current_owner_contract_feed is not None and args.owner_source_cache is not None:
            raise VerificationError("current owner-contract validation does not acquire owner sources")
        if getattr(args, "produce_owner_package_cache_output", None) is not None:
            if args.current_owner_contract_feed is not None:
                raise VerificationError(
                    "targeted owner-package production cannot validate a legacy feed"
                )
            if args.retain_windows_bundle_output is not None:
                raise VerificationError(
                    "targeted owner-package production cannot retain a Windows bundle"
                )
        if (
            getattr(args, "transition_from_sealed_preseal", False)
            and getattr(args, "produce_owner_package_cache_output", None) is None
        ):
            raise VerificationError(
                "sealed-next authority transition requires targeted owner-package production"
            )
        proposed_lock_outputs_supplied = (
            getattr(args, "proposed_package_plane_lock_output", None) is not None
            or getattr(args, "proposed_ui_owner_lock_output", None)
            is not None
        )
        if (
            proposed_lock_outputs_supplied
            and not getattr(args, "transition_from_sealed_preseal", False)
        ):
            raise VerificationError(
                "proposed lock outputs require sealed-next authority transition"
            )
        if getattr(args, "transition_from_sealed_preseal", False) and not (
            getattr(args, "proposed_package_plane_lock_output", None) is not None
            and getattr(args, "proposed_ui_owner_lock_output", None)
            is not None
        ):
            raise VerificationError(
                "sealed-next authority transition requires both proposed lock outputs"
            )
        cold_inputs_supplied = (
            getattr(args, "cold_core_runtime_bundle", None) is not None
            or getattr(args, "cold_hub_package_plane_receipt", None) is not None
            or getattr(args, "cold_hub_contract_feed", None) is not None
            or getattr(args, "cold_owner_contract_feed", None) is not None
        )
        if (
            getattr(args, "produce_owner_package_cache_output", None) is None
            and cold_inputs_supplied
        ):
            raise VerificationError(
                "cold producer inputs require --produce-owner-package-cache-output"
            )
        if cold_inputs_supplied and (
            getattr(args, "cold_core_runtime_bundle", None) is None
            or getattr(args, "cold_hub_package_plane_receipt", None) is None
        ):
            raise VerificationError(
                "cold owner-package production requires both cold input artifacts"
            )
        if (
            getattr(args, "owner_package_cache", None) is not None
            and cold_inputs_supplied
        ):
            raise VerificationError(
                "warm owner-package cache and cold producer inputs are mutually exclusive"
            )
        release_authority_supplied = (
            args.windows_release_version is not None
            or args.windows_release_channel is not None
        )
        if args.retain_windows_bundle_output is None and release_authority_supplied:
            raise VerificationError(
                "Windows release authority requires a retained Windows bundle output"
            )
        if args.retain_windows_bundle_output is not None:
            (
                args.windows_release_version,
                args.windows_release_channel,
            ) = require_windows_release_authority(
                args.windows_release_version,
                args.windows_release_channel,
            )
            try:
                args.receipt_output.relative_to(args.retain_windows_bundle_output)
            except ValueError:
                pass
            else:
                raise VerificationError(
                    "receipt output must be outside the retained Windows bundle"
                )
        if getattr(args, "produce_owner_package_cache_output", None) is not None:
            receipt = produce_owner_package_cache(args)
        elif args.current_owner_contract_feed is not None:
            lock = load_json(args.lock)
            validate_lock(lock)
            receipt = {
                "contractName": CURRENT_FEED_RECEIPT_CONTRACT,
                "contractVersion": 1,
                "currentOwnerContractFeed": (
                    validate_materialized_current_owner_contract_feed(
                        lock, args.current_owner_contract_feed
                    )
                ),
                "generatedAt": datetime.now(UTC)
                .replace(microsecond=0)
                .isoformat()
                .replace("+00:00", "Z"),
                "status": "passed",
            }
        else:
            receipt = verify(args)
        commit_verification_receipt(args, receipt)
    except BaseException as exc:
        try:
            rollback_pending_verification(args)
        except BaseException as rollback_error:
            print(
                "fresh-package-plane:error: verification failed and cleanup was unsafe: "
                f"{rollback_error}",
                file=sys.stderr,
            )
            return 2
        if isinstance(exc, (VerificationError, OSError, subprocess.SubprocessError)):
            print(f"fresh-package-plane:error: {exc}", file=sys.stderr)
            return 2
        raise
    print(f"fresh-package-plane:receipt={args.receipt_output}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
