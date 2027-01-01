const rank = { red: 0, yellow: 1, green: 2 };

export function recentCanaryResults(attempts, limit = 12) {
    // The archive index is newest first. Each attempt already carries the worst runner status.
    const workflows = new Map();
    for (const attempt of attempts) {
        if (!Object.hasOwn(rank, attempt.status)) continue;
        const workflowId = attempt.id.split('-')[0];
        const latest = workflows.get(workflowId);
        if (!latest) workflows.set(workflowId, { ...attempt, workflowId });
        else if (rank[attempt.status] > rank[latest.status]) latest.status = attempt.status;
    }
    return [...workflows.values()].slice(0, limit).reverse();
}
