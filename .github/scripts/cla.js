// Checks that everyone who wrote a pull request's commits has agreed to docs/CLA.md, and records an agreement on the
// cla-signatures branch when someone comments the sentence. .github/workflows/cla.yml runs it from main, never from
// the pull request.

const SENTENCE = "I have read and agree to the DispHub CLA";
const BRANCH = "cla-signatures";
const FILE = "signatures/version1/cla.json";
const WORKFLOW = "cla.yml";
// Never asked: the owner, and bots that open pull requests.
const EXEMPT = ["qlintenfx", "dependabot[bot]", "claude[bot]"];
// Marks the comment this script keeps up to date on each pull request.
const MARKER = "<!-- cla -->";

const simplify = (text) => text.trim().replace(/[.\s]+$/, "").toLowerCase();

module.exports = async ({ github, context, core }) => {
  const { owner, repo } = context.repo;
  const agreement = `https://github.com/${owner}/${repo}/blob/main/docs/CLA.md`;

  // The people behind a pull request: its author and the authors of its commits. Commits whose email isn't on a
  // GitHub account have only a name, and can't be agreed for until it is.
  const people = async (number) => {
    const pull = (await github.rest.pulls.get({ owner, repo, pull_number: number })).data;
    const commits = await github.paginate(github.rest.pulls.listCommits, {
      owner, repo, pull_number: number, per_page: 100,
    });
    const found = new Map([[pull.user.id, { login: pull.user.login, id: pull.user.id }]]);
    for (const commit of commits) {
      if (commit.author?.id) found.set(commit.author.id, { login: commit.author.login, id: commit.author.id });
      else found.set(`name:${commit.commit.author.name}`, { name: commit.commit.author.name });
    }
    return [...found.values()].filter((person) => !EXEMPT.includes(person.login?.toLowerCase()));
  };

  const signatures = async () => {
    try {
      const file = (await github.rest.repos.getContent({ owner, repo, path: FILE, ref: BRANCH })).data;
      return { list: JSON.parse(Buffer.from(file.content, "base64").toString("utf8")), sha: file.sha };
    } catch (error) {
      if (error.status !== 404) throw error;
      return { list: { signedContributors: [] }, sha: undefined };
    }
  };

  const missing = async (number) => {
    const { list } = await signatures();
    const agreed = new Set(list.signedContributors.map((signature) => signature.id));
    return (await people(number)).filter((person) => !agreed.has(person.id));
  };

  // Keeps one comment on the pull request: what's still needed, or thanks once everyone has agreed.
  const report = async (number, waiting) => {
    const comments = await github.paginate(github.rest.issues.listComments, {
      owner, repo, issue_number: number, per_page: 100,
    });
    const mine = comments.find((comment) => comment.user.login === "github-actions[bot]" && comment.body.includes(MARKER));
    let body;
    if (waiting.length === 0) {
      if (!mine) return;
      body = `${MARKER}\nEveryone here has agreed to the [contributor licence agreement](${agreement}). Thanks.`;
    } else {
      const accounts = waiting.filter((person) => person.login).map((person) => `@${person.login}`);
      const names = waiting.filter((person) => !person.login).map((person) => `\`${person.name.replace(/`/g, "'")}\``);
      body = `${MARKER}\nThanks for contributing to DispHub. Before this can be merged, please read the ` +
        `[contributor licence agreement](${agreement}) and agree to it by commenting exactly:\n\n` +
        `\`\`\`\n${SENTENCE}\n\`\`\`\n\nYou only need to do this once.`;
      if (accounts.length > 0) body += ` Still to agree: ${accounts.join(", ")}.`;
      if (names.length > 0) {
        body += `\n\nSome commits are by ${names.join(", ")}, whose email address isn't on a GitHub account. Add it ` +
          "to your account, or change the commits' author, then comment `recheck`.";
      }
    }
    if (!mine) await github.rest.issues.createComment({ owner, repo, issue_number: number, body });
    else if (mine.body !== body) await github.rest.issues.updateComment({ owner, repo, comment_id: mine.id, body });
  };

  // Only someone the pull request asks can agree on it. Two agreements at once can collide, so it tries again.
  const sign = async (user, number, comment) => {
    if (!(await people(number)).some((person) => person.id === user.id)) return false;
    for (let attempt = 1; ; attempt++) {
      const { list, sha } = await signatures();
      if (list.signedContributors.some((signature) => signature.id === user.id)) return true;
      list.signedContributors.push({
        name: user.login,
        id: user.id,
        comment_id: comment.id,
        created_at: comment.created_at,
        repoId: context.payload.repository.id,
        pullRequestNo: number,
      });
      try {
        await github.rest.repos.createOrUpdateFileContents({
          owner, repo, branch: BRANCH, path: FILE, sha,
          message: `@${user.login} has signed the CLA in ${owner}/${repo}#${number}`,
          content: Buffer.from(JSON.stringify(list, null, 2)).toString("base64"),
        });
        return true;
      } catch (error) {
        if (attempt >= 3 || ![409, 422].includes(error.status)) throw error;
      }
    }
  };

  // The required check is the pull request's own run, so a comment runs that again rather than answering itself.
  const recheck = async (number) => {
    const pull = (await github.rest.pulls.get({ owner, repo, pull_number: number })).data;
    const runs = (await github.rest.actions.listWorkflowRuns({
      owner, repo, workflow_id: WORKFLOW, event: "pull_request_target", head_sha: pull.head.sha, per_page: 1,
    })).data.workflow_runs;
    // A run that hasn't finished reads the agreements itself.
    if (runs.length === 0 || runs[0].status !== "completed" || runs[0].conclusion === "success") return;
    await github.rest.actions.reRunWorkflow({ owner, repo, run_id: runs[0].id });
  };

  if (context.eventName === "pull_request_target") {
    const number = context.payload.pull_request.number;
    const waiting = await missing(number);
    await report(number, waiting);
    if (waiting.length > 0) {
      core.setFailed(`Waiting for ${waiting.map((person) => person.login ?? person.name).join(", ")} to agree to the CLA.`);
    }
    return;
  }

  const { comment, issue } = context.payload;
  const text = simplify(comment.body);
  if (text === "recheck") {
    await recheck(issue.number);
  } else if (text === simplify(SENTENCE) && (await sign(comment.user, issue.number, comment))) {
    // An agreement covers every open pull request of theirs, so check those again too.
    const open = await github.paginate(github.rest.pulls.list, { owner, repo, state: "open", per_page: 100 });
    const theirs = open.filter((pull) => pull.user.id === comment.user.id).map((pull) => pull.number);
    for (const number of new Set([issue.number, ...theirs])) await recheck(number);
  }
};
