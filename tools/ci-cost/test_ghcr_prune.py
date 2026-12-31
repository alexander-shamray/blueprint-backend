"""The prune's suite: what it keeps is the subject, over a fake registry and a fake REST API.

    cd tools/ci-cost && py -3.14 -m unittest
"""

import contextlib
import io
import re
import unittest
import zlib
from collections import Counter
from datetime import datetime, timedelta, timezone
from pathlib import Path
from unittest import mock

import ghcr_prune

REPO = "owner/repo"
NOW = datetime(2026, 11, 9, tzinfo=timezone.utc)
RECENT = "2026-11-08T00:00:00Z"
OLD = "2026-10-01T00:00:00Z"


def digest(name):
    return "sha256:" + name.encode().hex().ljust(64, "0")


def commit(name):
    return name.encode().hex().ljust(40, "0")


def referrer_tag(name):
    return digest(name).replace(":", "-")


def version(name, tags=(), when=OLD, updated=None):
    return {
        "id": zlib.crc32(name.encode()),
        "name": digest(name),
        "created_at": when,
        "updated_at": updated or when,
        "metadata": {"container": {"tags": list(tags)}}}


def image_family(name, when=OLD, tags=None):
    """One published image as the registry holds it: an index, its two children, the referrers tag and a bundle."""
    return [
        version(name, tags if tags is not None else [commit(name)], when),
        version(f"{name}-platform", when=when),
        version(f"{name}-attestation", when=when),
        version(f"{name}-referrers", [referrer_tag(name)], when),
        version(f"{name}-bundle", when=when)]


def family_manifests(name):
    return {
        digest(name): {"manifests": [
            {"digest": digest(f"{name}-platform")},
            {"digest": digest(f"{name}-attestation")}]},
        digest(f"{name}-referrers"): {"manifests": [{"digest": digest(f"{name}-bundle")}]}}


class Registry:
    def __init__(self, *names, refuse=()):
        self.bodies, self.refuse = {}, set(refuse)
        for name in names:
            self.bodies.update(family_manifests(name))

    def __call__(self, package, reference):
        if reference in self.refuse:
            raise LookupError(f"{package}@{reference}: HTTP 500")
        return self.bodies.get(reference, {})


def names_of(versions):
    return {row["name"] for row in versions}


def newer_images():
    """Enough recent images that an old one is not among the newest, which would keep it."""
    return [version(f"newer{n}", [commit(f"newer{n}")], RECENT) for n in range(ghcr_prune.KEEP_NEWEST)]


class Plan(unittest.TestCase):
    def going(self, versions, registry, rolled=frozenset(), package="pkg"):
        return names_of(ghcr_prune.plan(registry, package, versions, set(rolled), NOW, workers=1))

    def test_an_old_image_nothing_names_goes_with_everything_only_it_needs(self):
        versions = image_family("gone") + [version("orphan")]
        self.assertEqual(self.going(versions + newer_images(), Registry("gone")), names_of(versions))

    def test_a_recent_image_keeps_its_children_signature_and_attestations_however_old_they_are(self):
        versions = [version("kept", [commit("kept")], RECENT)] + image_family("kept")[1:]
        self.assertEqual(self.going(versions, Registry("kept")), set())

    def test_the_main_tag_keeps_an_old_image_and_its_whole_family(self):
        versions = image_family("current", tags=[commit("current"), "main"]) + newer_images()
        self.assertEqual(self.going(versions, Registry("current")), set())

    def test_a_tag_the_rollout_named_keeps_an_old_image_and_its_whole_family(self):
        versions = image_family("rolled") + newer_images()
        self.assertEqual(self.going(versions, Registry("rolled"), {commit("rolled")}), set())

    def test_a_tag_that_is_no_commit_or_referrer_was_put_there_by_hand_and_stays(self):
        versions = image_family("release", tags=["v1.2.3"]) + newer_images()
        self.assertEqual(self.going(versions, Registry("release")), set())

    def test_a_digest_the_rollout_recorded_stays_after_a_rebuild_moves_its_commit_tag(self):
        """ADR-201: the rebuilt bytes took the commit tag, and the rollout's own tag keeps what a release pins."""
        versions = (image_family("pinned", tags=["rollout-42-1"]) + image_family("rebuilt", tags=[commit("pinned")])
                    + newer_images())
        self.assertEqual(self.going(versions, Registry("pinned", "rebuilt"), {commit("pinned")}), set())

    def test_only_the_newest_images_outlast_the_window(self):
        count = ghcr_prune.KEEP_NEWEST + 2
        versions = [version(f"i{n}", [commit(f"i{n}")], f"2026-09-{n + 1:02d}T00:00:00Z") for n in range(count)]
        self.assertEqual(self.going(versions, Registry()), {digest("i0"), digest("i1")})

    def test_a_rebuild_that_tagged_an_old_version_counts_from_when_it_was_tagged(self):
        versions = [version("rebuilt", [commit("rebuilt")], OLD, updated=RECENT)]
        versions += [version(f"i{n}", [commit(f"i{n}")], "2026-10-02T00:00:00Z") for n in range(ghcr_prune.KEEP_NEWEST)]
        self.assertNotIn(digest("rebuilt"), self.going(versions, Registry()))

    def test_an_untagged_version_inside_the_window_stays_whatever_names_it(self):
        self.assertEqual(self.going([version("fresh", when=RECENT)], Registry()), set())

    def test_a_conformance_image_past_the_common_window_keeps_its_whole_family_until_its_own_ends(self):
        """ADR-371: a consumer elsewhere pins the digest, whether or not a rebuild took its commit tag."""
        expired = "2026-01-01T00:00:00Z"
        kept = image_family("pinned") + [version("rebuilt")]
        gone = image_family("gone", when=expired)
        versions = kept + gone + newer_images()
        registry = Registry("pinned", "gone")
        self.assertEqual(self.going(versions, registry, package="repo/some-conformance"), names_of(gone))
        self.assertEqual(self.going(versions, registry, package="repo/some-api"), names_of(kept + gone))

    def test_a_manifest_left_unread_judges_nothing(self):
        versions = image_family("kept", when=RECENT) + [version("orphan")]
        with self.assertRaisesRegex(LookupError, "HTTP 500"):
            self.going(versions, Registry("kept", refuse=[digest("kept-platform")]))

    def test_an_image_goes_before_its_referrers_and_they_before_their_bundles_oldest_first(self):
        bundle = version("bundle", when="2026-09-01T00:00:00Z")
        referrers = version("referrers", [referrer_tag("newer")], "2026-09-02T00:00:00Z")
        newer, older = (version(name, [commit(name)], when) for name, when in (
            ("newer", "2026-10-02T00:00:00Z"),
            ("older", "2026-10-01T00:00:00Z")))
        order = sorted([bundle, referrers, newer, older], key=ghcr_prune.deletion_order)
        self.assertEqual(
            [row["name"] for row in order],
            [digest("older"), digest("newer"), digest("referrers"), digest("bundle")])


class RolledTags(unittest.TestCase):
    def fetch(self, titles, total=None):
        runs = [{"id": n, "display_title": title} for n, title in enumerate(titles)]

        def answer(path):
            if "per_page=1&" in path or path.endswith("per_page=1"):
                return {"total_count": len(runs) if total is None else total, "workflow_runs": []}
            page = int(re.search(r"[?&]page=(\d+)", path)[1])
            return {"workflow_runs": runs if page == 1 else []}

        return answer

    def test_the_title_deploy_yml_writes_names_the_commit(self):
        self.assertEqual(
            ghcr_prune.rolled_tags(self.fetch([f"Roll catalog-api to {commit('a')}"]), REPO),
            {commit("a")})

    def test_a_tag_the_rollout_refuses_names_nothing_and_stops_nothing(self):
        titles = ["Roll catalog-api to main", "Roll catalog-api to a b", "Roll catalog-api to "]
        self.assertEqual(ghcr_prune.rolled_tags(self.fetch(titles), REPO), set())

    def test_a_title_it_cannot_read_refuses_rather_than_missing_a_tag(self):
        with self.assertRaisesRegex(LookupError, "names no tag"):
            ghcr_prune.rolled_tags(self.fetch(["Deploy"]), REPO)

    def test_more_rollouts_than_the_endpoint_answers_refuses(self):
        with self.assertRaisesRegex(LookupError, "could be missed"):
            ghcr_prune.rolled_tags(self.fetch([], total=ghcr_prune.SEARCH_CAP + 1), REPO)

    def test_deploy_yml_writes_the_title_this_reads(self):
        # A renamed run-name would have the prune refuse every run once a dispatch carried it.
        workflow = Path(__file__).parents[2] / ".github" / "workflows" / "deploy.yml"
        written = re.search(
            r"format\('(Roll \{0\} to \{1\})', inputs\.workload, inputs\.tag\)",
            workflow.read_text(encoding="utf-8"))
        self.assertIsNotNone(written, "deploy.yml's run-name no longer names the workload and the tag")
        self.assertIsNotNone(ghcr_prune.ROLLOUT_TITLE.fullmatch(written[1].format("catalog-api", "abc")))

    def test_deploy_yml_records_a_tag_this_keeps(self):
        # ADR-201: a record shaped like a commit or a referrers tag would protect nothing.
        workflow = Path(__file__).parents[2] / ".github" / "workflows" / "deploy.yml"
        written = re.search(
            r"RECORD: (\S*)\$\{\{ github\.run_id \}\}(\S*)\$\{\{ github\.run_attempt \}\}\s*$",
            workflow.read_text(encoding="utf-8"),
            re.MULTILINE)
        self.assertIsNotNone(written, "deploy.yml no longer records a tag of the run's own on what it verified")
        recorded = version("pinned", [f"{written[1]}42737{written[2]}1"])
        self.assertEqual(ghcr_prune.kept_for_themselves([recorded], set(), NOW), [recorded])


class ImagePackages(unittest.TestCase):
    def test_the_shipped_matrix_names_each_image_under_the_repository(self):
        packages = ghcr_prune.image_packages(REPO)
        self.assertIn("repo/gateway", packages)
        self.assertIn("repo/bff-migrator", packages)
        self.assertEqual(len(packages), len(set(packages)))
        self.assertFalse([package for package in packages if "$" in package or "{" in package])

    def test_the_count_is_the_matrix_s_own(self):
        text = ghcr_prune.CI_WORKFLOW.read_text(encoding="utf-8")
        strategy = text[text.index("&image-legs"):text.index("*image-legs")]
        self.assertEqual(len(ghcr_prune.image_packages(REPO)), len(re.findall(r"\bdockerfile:", strategy)))

    def test_each_conformance_suite_s_image_and_no_other_has_the_longer_window(self):
        root = Path(ghcr_prune.__file__).parents[2]
        legs = re.findall(
            r"^\s+image: ([a-z0-9-]+)\s*\n\s+dockerfile: (\S+)",
            ghcr_prune.CI_WORKFLOW.read_text(encoding="utf-8"),
            re.MULTILINE)
        suites = {path.relative_to(root).as_posix() for path in root.glob("tests/*.Conformance.Tests/Dockerfile")}
        longer = {dockerfile for image, dockerfile in legs
                  if ghcr_prune.keep_days(f"repo/{image}") == ghcr_prune.CONFORMANCE_KEEP_DAYS}
        # A platform with no sample service has no such suite, so what must not be empty is the read of the legs.
        self.assertTrue(legs)
        self.assertEqual(longer, suites)

    def test_a_workflow_that_names_no_image_refuses(self):
        with self.assertRaisesRegex(LookupError, "names no image"):
            ghcr_prune.image_packages(REPO, mock.Mock(read_text=lambda encoding: "jobs: {}\n"))


class LayerCache(unittest.TestCase):
    def test_compose_yml_writes_the_cache_to_the_package_this_judges(self):
        # A renamed cache would leave the new package unpruned and this one judged empty.
        workflow = Path(__file__).parents[2] / ".github" / "workflows" / "compose.yml"
        written = re.search(
            r"^\s+LAYER_CACHE: ghcr\.io/\$\{\{ github\.repository \}\}/(\S+)\s*$",
            workflow.read_text(encoding="utf-8"),
            re.MULTILINE)
        self.assertIsNotNone(written, "compose.yml no longer names its layer cache under the repository")
        self.assertEqual(f"repo/{written[1]}", ghcr_prune.cache_package(REPO))

    def test_the_phone_sign_in_builds_read_the_package_compose_yml_writes(self):
        # A copy left behind by a rename would read a package nothing writes, and build cold unnoticed.
        workflows = Path(__file__).parents[2] / ".github" / "workflows"
        package = ghcr_prune.cache_package(REPO).split("/", 1)[1]
        phone = (workflows / "phone-sign-in.yml").read_text(encoding="utf-8")
        ci = (workflows / "ci.yml").read_text(encoding="utf-8")
        repository = r"ghcr\.io/\$\{\{ github\.repository \}\}"
        self.assertRegex(phone, rf"(?m)^\s+LAYER_CACHE: {repository}/{package}:keycloak\s*$")
        self.assertIn(f'ref=$REGISTRY/{package}:keycloak"', ci)

    def test_every_untagged_version_goes_however_recent_and_every_tagged_one_stays_however_old(self):
        tagged = version("service", ["catalog-api"], OLD)
        replaced = [version("replaced", when=RECENT), version("older", when=OLD)]
        self.assertEqual(ghcr_prune.cache_plan([tagged, *replaced]), replaced)


class Shares(unittest.TestCase):
    def pairs(self, package, count, when=OLD, tags=False):
        return [(package, version(f"{package}{n}", [commit(f"{package}{n}")] if tags else (), when))
                for n in range(count)]

    def taken(self, doomed, cap):
        return Counter(package for package, _ in ghcr_prune.within_cap(doomed, cap))

    def test_each_package_has_the_cap_in_proportion_to_its_backlog(self):
        doomed = self.pairs("images", 60, tags=True) + self.pairs("cache", 40, RECENT)
        self.assertEqual(self.taken(doomed, 10), {"images": 6, "cache": 4})

    def test_a_package_with_one_version_to_lose_is_not_crowded_out(self):
        doomed = self.pairs("large", 100) + self.pairs("small", 1, RECENT)
        self.assertEqual(self.taken(doomed, 10), {"large": 9, "small": 1})

    def test_a_package_loses_its_tags_before_what_they_name_and_the_oldest_first(self):
        untagged, newer, older = version("untagged"), version("newer", [commit("newer")], "2026-10-02T00:00:00Z"), \
            version("older", [commit("older")])
        doomed = [("pkg", untagged), ("pkg", newer), ("pkg", older)]
        self.assertEqual(ghcr_prune.within_cap(doomed, 2), [("pkg", older), ("pkg", newer)])

    def test_a_backlog_under_the_cap_goes_whole(self):
        doomed = self.pairs("images", 3) + self.pairs("cache", 2)
        self.assertEqual(self.taken(doomed, 5), {"images": 3, "cache": 2})


# What a job's token is allowed in an hour (ADR-444).
HOUR = 5000


def log_of(owed, *before):
    """A job's log as GitHub returns it: a byte-order mark, an instant before every line, and a command's colours."""
    lines = [
        "\x1b[36;1mpython tools/ci-cost/ghcr_prune.py\x1b[0m",
        *before,
        f"{owed} versions in all, of which a run deletes at most 400",
        "400 versions deleted"]
    return "\ufeff" + "\r\n".join(f"2026-11-06T12:00:00.0000000Z {line}" for line in lines)


def hour_with(left, limit=HOUR):
    """What rate_limit answers with that many of the hour's requests left."""
    core = {"limit": limit, "used": limit - left, "remaining": left, "reset": int(NOW.timestamp())}
    return {"resources": {"core": core}}


class Main(unittest.TestCase):
    def setUp(self):
        self.versions = image_family("gone") + newer_images()
        self.deleted = []
        # The earlier runs, newest first: a log, an error its read meets, or None for one that was skipped.
        self.earlier = []
        # The event of each, a schedule's where this names none.
        self.events = []
        # What each read of the hour's requests answers, the last one from then on.
        self.hour = [HOUR]
        self.paths = []
        self.asked = []

    def read_log(self, path):
        answer = self.earlier[int(re.search(r"/actions/jobs/(\d+)/logs$", path)[1])]
        if isinstance(answer, Exception):
            raise answer
        return answer

    def fetch(self, path):
        self.paths.append(path)
        if path == "rate_limit":
            left = self.hour.pop(0) if len(self.hour) > 1 else self.hour[0]
            return hour_with(left)
        page = re.search(r"[?&]page=(\d+)", path)
        first = page is None or page[1] == "1"
        if "workflows/ghcr-prune.yml" in path:
            self.asked.append(path)
            runs = [{
                "id": n,
                "event": self.events[n] if n < len(self.events) else "schedule",
                "created_at": f"run-{n}",
                "conclusion": "skipped" if log is None else "failure"}
                    for n, log in enumerate(self.earlier)]
            size = int(re.search(r"[?&]per_page=(\d+)", path)[1])
            start = (int(page[1]) - 1) * size if page else 0
            return {"workflow_runs": runs[start:start + size]}
        attempt = re.search(r"/actions/runs/(\d+)/attempts/1/jobs$", path)
        if attempt:
            return {"jobs": [{"id": 99, "name": "file"}, {"id": int(attempt[1]), "name": "prune"}]}
        if "actions/workflows" in path:
            return {"total_count": 0, "workflow_runs": []}
        if path.startswith("users/") and "/packages" not in path:
            return {"type": "User"}
        if "/versions" in path:
            if "repo%2Fmissing" in path:
                raise LookupError(f"{path}: gh: Package not found. (HTTP 404)")
            return self.versions if first else []
        # What a job's GITHUB_TOKEN answered on 2026-11-09, in the first run that was not a person's.
        raise LookupError(f"{path}: gh: Invalid argument. (HTTP 400)")

    def run_main(self, *argv, registry=None, delete=None, packages=None):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = ghcr_prune.main(
                ["--repo", REPO, *argv],
                fetch=self.fetch,
                manifest=registry or Registry("gone"),
                now=NOW,
                delete=delete or self.deleted.append,
                packages=packages or ["repo/pkg"],
                read_log=self.read_log)
        return code, out.getvalue()

    def run_over_the_cap(self, *earlier, **options):
        """A run that finds five versions, deletes two and leaves three, one more than the next may delete."""
        self.versions = [version(f"v{n}") for n in range(5)]
        self.earlier = list(earlier)
        with mock.patch.object(ghcr_prune, "MAX_DELETES", 2):
            return self.run_main("--delete", **options)

    def test_without_the_flag_it_reports_and_deletes_nothing(self):
        code, out = self.run_main()
        self.assertEqual((code, self.deleted), (0, []))
        self.assertIn("5 versions in all", out)
        self.assertIn("Nothing deleted", out)

    def test_with_the_flag_it_deletes_by_version_id_under_the_escaped_package(self):
        self.run_main("--delete")
        self.assertEqual(len(self.deleted), 5)
        self.assertTrue(all("/packages/container/repo%2Fpkg/versions/" in path for path in self.deleted))

    def test_a_capped_run_takes_the_image_and_leaves_its_children_for_a_later_one(self):
        self.versions = image_family("gone") + newer_images()
        with mock.patch.object(ghcr_prune, "MAX_DELETES", 1):
            self.run_main("--delete")
        self.assertEqual(
            self.deleted,
            [f"users/owner/packages/container/repo%2Fpkg/versions/"
             f"{version('gone')['id']}"])

    def test_only_the_packages_it_was_given_are_read_and_the_owners_listing_is_never_asked(self):
        code, _ = self.run_main("--delete")
        self.assertEqual(code, 0)
        self.assertTrue(all("repo%2Fpkg" in path for path in self.deleted))

    def test_a_package_it_cannot_read_fails_the_run_and_the_others_are_still_judged(self):
        code, out = self.run_main("--delete", packages=["repo/missing", "repo/pkg"])
        self.assertEqual((code, len(self.deleted)), (1, 5))
        self.assertIn("repo/missing: nothing judged", out)

    def test_unmatrixed_lists_the_repository_s_packages_the_matrix_dropped_and_changes_nothing(self):
        listing = [
            {"name": "repo/pkg", "repository": {"full_name": REPO}},
            {"name": "repo/old", "repository": {"full_name": REPO}},
            {"name": "other/img", "repository": {"full_name": "owner/other"}},
            {"name": "loose"}]
        fetch = self.fetch
        self.fetch = lambda path: (listing if "package_type=container" in path and "page=1" in path else []
                                   if "package_type=container" in path else fetch(path))
        code, out = self.run_main("--unmatrixed")
        self.assertEqual((code, self.deleted), (1, []))
        self.assertIn("repo/old: in no image leg", out)
        self.assertNotIn("other/img", out)
        self.assertNotIn("loose", out)

    def test_unmatrixed_is_clean_when_the_matrix_names_every_package(self):
        listing = [{"name": "repo/pkg", "repository": {"full_name": REPO}}]
        fetch = self.fetch
        self.fetch = lambda path: (listing if "package_type=container" in path and "page=1" in path else []
                                   if "package_type=container" in path else fetch(path))
        code, out = self.run_main("--unmatrixed")
        self.assertEqual(code, 0)
        self.assertIn("0 packages the matrix dropped", out)

    def listing_fetch(self, listing):
        fetch = self.fetch
        return lambda path: (listing if "package_type=container" in path and "page=1" in path else []
                             if "package_type=container" in path else fetch(path))

    def test_unmatrixed_sets_the_layer_cache_aside_since_a_run_judges_it(self):
        self.fetch = self.listing_fetch([
            {"name": "repo/pkg", "repository": {"full_name": REPO}},
            {"name": "repo/compose-cache", "repository": {"full_name": REPO}}])
        code, out = self.run_main("--unmatrixed")
        self.assertEqual(code, 0)
        self.assertNotIn("compose-cache", out)

    def test_the_layer_cache_loses_its_untagged_versions_and_no_manifest_is_read(self):
        self.versions = [version("service", ["catalog-api"]), version("replaced", when=RECENT)]
        code, _ = self.run_main(
            "--delete",
            registry=Registry(refuse=[digest("service"), digest("replaced")]),
            packages=["repo/compose-cache"])
        self.assertEqual(
            (code, self.deleted),
            (
                0,
                [f"users/owner/packages/container/repo%2Fcompose-cache/versions/"
                 f"{version('replaced')['id']}"]))

    def test_a_run_given_no_packages_judges_the_matrix_and_the_layer_cache(self):
        out = io.StringIO()
        with mock.patch.object(ghcr_prune, "image_packages", return_value=["repo/pkg"]), \
                contextlib.redirect_stdout(out):
            code = ghcr_prune.main(["--repo", REPO], fetch=self.fetch, manifest=Registry("gone"), now=NOW)
        # The refusal line names the package too, so only a count says it was judged.
        self.assertEqual(code, 0)
        self.assertRegex(out.getvalue(), r"repo/pkg: \d+ versions")
        self.assertRegex(out.getvalue(), r"repo/compose-cache: \d+ versions")

    def test_unmatrixed_matches_the_repository_whatever_its_case(self):
        self.fetch = self.listing_fetch([
            {"name": "repo/pkg", "repository": {"full_name": REPO.upper()}},
            {"name": "repo/old", "repository": {"full_name": REPO.upper()}}])
        code, out = self.run_main("--unmatrixed")
        self.assertEqual(code, 1)
        self.assertIn("repo/old: in no image leg", out)

    def test_unmatrixed_with_none_of_the_matrix_s_packages_listed_is_refused_not_clean(self):
        self.fetch = self.listing_fetch([{"name": "other/img", "repository": {"full_name": "owner/other"}}])
        code, out = self.run_main("--unmatrixed")
        self.assertEqual(code, 2)
        self.assertIn("nothing judged", out)
        self.assertNotIn("0 packages the matrix dropped", out)

    def test_unmatrixed_with_a_refused_listing_says_nothing_was_judged(self):
        code, out = self.run_main("--unmatrixed")
        self.assertEqual(code, 2)
        self.assertIn("nothing judged", out)

    def test_delete_and_unmatrixed_are_alternatives(self):
        with contextlib.redirect_stderr(io.StringIO()) as err, self.assertRaises(SystemExit):
            self.run_main("--delete", "--unmatrixed")
        self.assertIn("not allowed with", err.getvalue())

    def test_a_run_deletes_no_more_than_the_cap(self):
        self.versions = [version(f"v{n}") for n in range(ghcr_prune.MAX_DELETES + 3)]
        self.run_main("--delete")
        self.assertEqual(len(self.deleted), ghcr_prune.MAX_DELETES)

    def test_a_backlog_that_grew_fails_the_run_and_says_from_what(self):
        code, out = self.run_over_the_cap(log_of("4"))
        self.assertEqual((code, len(self.deleted)), (1, 2))
        self.assertIn("::error::3 versions left", out)
        self.assertIn("found 5 and the run of run-0 found 4", out)
        self.assertNotIn("\x1b", out)

    def test_a_backlog_that_shrinks_passes_and_is_reported(self):
        code, out = self.run_over_the_cap(log_of("7,628"))
        self.assertEqual((code, len(self.deleted)), (0, 2))
        self.assertNotIn("::error::", out)
        self.assertIn("the backlog shrinks: this run found 5 and the run of run-0 found 7,628", out)

    def test_a_level_backlog_passes_and_is_reported(self):
        code, out = self.run_over_the_cap(log_of("5"))
        self.assertEqual(code, 0)
        self.assertNotIn("::error::", out)
        self.assertIn("the backlog is level", out)

    def test_a_schedule_with_no_run_old_enough_passes_with_a_warning(self):
        for earlier in ([], [None]):
            with self.subTest(earlier=earlier):
                code, out = self.run_over_the_cap(*earlier)
                self.assertEqual(code, 0)
                self.assertIn("::warning::3 versions left", out)

    def test_earlier_runs_that_hold_no_backlog_pass_with_a_warning(self):
        partial = log_of("9", "repo/img: nothing judged, a read was refused: HTTP 500")
        expired = LookupError("gh: Server Error (HTTP 410)")
        for name, log in (("expired", expired), ("cut short", "no figure"), ("partial", partial)):
            with self.subTest(name):
                code, out = self.run_over_the_cap(log)
                self.assertEqual(code, 0)
                self.assertNotIn("::error::", out)
                self.assertIn("::warning::3 versions left", out)
                self.assertIn("run 0: its log", out)

    def test_an_earlier_log_that_was_refused_fails_the_run_whatever_the_others_hold(self):
        refused = LookupError("gh: Forbidden (HTTP 403)")
        for name, logs in (("alone", [refused]), ("beside one with no figure", ["no figure", refused, "no figure"])):
            with self.subTest(name):
                code, out = self.run_over_the_cap(*logs)
                self.assertEqual(code, 1)
                self.assertIn("::error::3 versions left", out)
                self.assertIn("no earlier backlog was read", out)

    def test_a_refused_listing_of_the_earlier_runs_fails_the_run(self):
        fetch = self.fetch

        def refuse(path):
            if "workflows/ghcr-prune.yml" in path:
                raise LookupError("HTTP 403")
            return fetch(path)

        self.fetch = refuse
        code, out = self.run_over_the_cap(log_of("9"))
        self.assertEqual(code, 1)
        self.assertIn("no earlier backlog was read", out)

    def test_a_run_that_gives_no_backlog_hands_over_to_the_one_before_it(self):
        code, out = self.run_over_the_cap(LookupError("HTTP 410"), None, "no figure", log_of("4"), log_of("9"))
        self.assertEqual(code, 1)
        self.assertIn("run-3 found 4", out)

    def test_a_long_pause_by_the_variable_does_not_hide_the_run_before_it(self):
        code, out = self.run_over_the_cap(*[None] * 101, log_of("4"))
        self.assertEqual(code, 1)
        self.assertIn("run-101 found 4", out)

    def test_a_run_a_push_started_gives_the_earlier_backlog_and_a_dispatch_does_not(self):
        self.events = ["workflow_dispatch", "workflow_run", "schedule"]
        code, out = self.run_over_the_cap(log_of("9"), log_of("4"), log_of("8"))
        self.assertEqual(code, 1)
        self.assertIn("the run of run-1 found 4", out)

    def test_a_run_that_stood_down_hands_over_to_the_one_before_it(self):
        self.hour = [ghcr_prune.RUN_REQUESTS - 1]
        _, stood_down = self.run_main("--delete")
        self.hour = [HOUR]
        code, out = self.run_over_the_cap(stood_down, log_of("4"))
        self.assertEqual(code, 1)
        self.assertIn("the run of run-1 found 4", out)

    def test_a_deleting_run_the_hour_cannot_pay_for_asks_nothing_else_and_passes(self):
        self.hour = [ghcr_prune.RUN_REQUESTS - 1]
        code, out = self.run_main("--delete")
        self.assertEqual((code, self.deleted, self.paths), (0, [], ["rate_limit"]))
        self.assertIn("::notice::nothing read or deleted", out)

    def test_a_deleting_run_logs_the_hours_figure_each_time_it_asks(self):
        # A run that deletes prints nothing else to say which limit GitHub counts its token against (ADR-432).
        self.hour = [950, 640]
        _, out = self.run_main("--delete")
        reset = ghcr_prune.stamp(NOW)
        self.assertIn(f"the hour's requests at the start: 950 of 5,000 left, 4,050 used, reset at {reset}", out)
        self.assertIn(f"the hour's requests before deleting: 640 of 5,000 left, 4,360 used, reset at {reset}", out)

    def test_a_run_deletes_no_more_than_the_hour_has_left_above_the_reserve(self):
        for left, deletions in ((ghcr_prune.RESERVE + 2, 2), (ghcr_prune.RESERVE - 1, 0)):
            with self.subTest(left=left):
                self.deleted = []
                self.hour = [ghcr_prune.RUN_REQUESTS, left]
                code, out = self.run_main("--delete")
                self.assertEqual((code, len(self.deleted)), (0, deletions))
                self.assertIn(f"{deletions} deletions at most", out)

    def test_several_runs_in_one_hour_delete_and_never_spend_it(self):
        spent = 0
        fetch, taken = self.fetch, 0
        self.versions = [version(f"v{n}") for n in range(2000)]

        def counted(path):
            nonlocal spent
            if path == "rate_limit":
                return hour_with(HOUR - spent)
            # Each listing page stands for the hundred a real run reads.
            spent += 100 if "/versions" in path else 1
            return fetch(path)

        def delete(path):
            nonlocal spent, taken
            spent += 1
            taken += 1

        self.fetch = counted
        after = []
        for _ in range(20):
            self.assertEqual(self.run_main("--delete", delete=delete)[0], 0)
            self.assertLess(spent, HOUR)
            after.append(taken)
        self.assertEqual(after[:2], [ghcr_prune.MAX_DELETES, 2 * ghcr_prune.MAX_DELETES])
        # The last runs found too little left and stood down.
        self.assertEqual(after[-2], after[-1])

    def test_a_report_never_asks_what_the_hour_has_left(self):
        self.run_main()
        self.assertNotIn("rate_limit", self.paths)

    def test_only_runs_as_old_as_the_span_are_asked_for(self):
        self.run_over_the_cap(log_of("9"))
        self.assertEqual(len(self.asked), 1)
        cut = (NOW - timedelta(days=2)).strftime("%Y-%m-%dT%H%%3A%M%%3A%SZ")
        self.assertIn(f"created=%3C%3D{cut}&", self.asked[0])

    def test_a_backlog_missing_a_package_is_not_compared(self):
        code, out = self.run_over_the_cap(log_of("9"), packages=["repo/missing", "repo/pkg"])
        self.assertEqual((code, self.asked), (1, []))
        self.assertNotIn("shrinks", out)

    def test_a_run_s_own_report_is_what_a_later_run_reads(self):
        _, whole = self.run_main()
        _, partial = self.run_main(packages=["repo/missing", "repo/pkg"])
        self.assertEqual(ghcr_prune.owed_in(whole), 5)
        self.assertIsNone(ghcr_prune.owed_in(partial))

    def test_the_workflow_s_job_is_the_one_whose_log_is_read(self):
        # A renamed file or job would leave every later run without an earlier figure.
        name = re.search(r"workflows/([^/]+)/runs", ghcr_prune.PRUNE_RUNS)[1]
        workflow = (Path(__file__).parents[2] / ".github" / "workflows" / name).read_text(encoding="utf-8")
        self.assertRegex(workflow, rf"(?m)^  {ghcr_prune.PRUNE_JOB}:\n(?:    .*\n)+?      actions: read$")
        self.assertIn("ghcr_prune.py", workflow)
        # And so would an event the workflow no longer starts on.
        for event in ghcr_prune.PRUNE_EVENTS:
            self.assertRegex(workflow, rf"(?m)^  {event}:$")

    def test_a_push_run_follows_the_workflow_that_pushes_the_images(self):
        workflows = Path(__file__).parents[2] / ".github" / "workflows"
        workflow = (workflows / "ghcr-prune.yml").read_text(encoding="utf-8")
        followed = re.search(r"(?m)^  workflow_run:\n    workflows: \[(.+)\]$", workflow)[1]
        self.assertRegex(ghcr_prune.CI_WORKFLOW.read_text(encoding="utf-8"), rf"(?m)^name: {followed}$")
        self.assertIn("github.event.workflow_run.event == 'push'", workflow)

    def test_a_run_that_leaves_what_the_next_can_delete_passes(self):
        self.versions = [version(f"v{n}") for n in range(4)]
        with mock.patch.object(ghcr_prune, "MAX_DELETES", 2):
            code, out = self.run_main("--delete")
        self.assertEqual((code, len(self.deleted), self.asked), (0, 2, []))
        self.assertNotIn("::error::", out)

    def test_a_report_passes_whatever_the_backlog(self):
        self.versions = [version(f"v{n}") for n in range(5)]
        with mock.patch.object(ghcr_prune, "MAX_DELETES", 2):
            code, _ = self.run_main()
        self.assertEqual((code, self.deleted), (0, []))

    def test_a_package_with_an_unread_manifest_is_reported_failed_and_loses_nothing(self):
        self.versions = image_family("kept", when=RECENT) + [version("orphan")]
        code, out = self.run_main("--delete", registry=Registry("kept", refuse=[digest("kept")]))
        self.assertEqual((code, self.deleted), (1, []))
        self.assertIn("nothing judged", out)

    def test_a_refused_delete_fails_the_run_and_keeps_what_the_tag_still_names(self):
        tried = []

        def refuse(path):
            tried.append(path)
            raise LookupError(f"{path}: HTTP 403")

        code, out = self.run_main("--delete", delete=refuse)
        self.assertEqual((code, len(tried)), (1, 1))
        self.assertIn("not deleted", out)
        self.assertEqual(tried[0].rsplit("/", 1)[1], str(version("gone")["id"]))


if __name__ == "__main__":
    unittest.main()
