import { expect, test, type Page } from '@playwright/test';
import { randomUUID } from 'node:crypto';
import { Client } from 'pg';

const apiUrl = required('E2E_API_URL');
const departmentId = required('E2E_DEPARTMENT_ID');
const operatorKey = required('E2E_OPERATOR_KEY');
const operatorId = required('E2E_OPERATOR_ID');
const managerKey = required('E2E_MANAGER_KEY');
const outsiderKey = required('E2E_OUTSIDER_KEY');
const taskId = required('E2E_TASK_ID');
const instanceId = required('E2E_INSTANCE_ID');
const forbiddenTaskId = required('E2E_FORBIDDEN_TASK_ID');
const forbiddenInstanceId = required('E2E_FORBIDDEN_INSTANCE_ID');
const orderIds = JSON.parse(required('E2E_ORDER_IDS')) as string[];

test.describe.configure({ mode: 'serial' });

function required(name: string): string {
  const value = process.env[name];
  if (!value) throw new Error(`${name} is required.`);
  return value;
}

async function login(page: Page, apiKey: string): Promise<void> {
  await page.goto('/');
  await expect(page.getByTestId('e2e-identity')).toBeVisible();
  await page.getByTestId('e2e-api-key').fill(apiKey);
  await page.getByTestId('e2e-department').selectOption(departmentId);
  await page.getByTestId('e2e-use-identity').click();
  await expect(page.getByTestId('e2e-identity-status')).toHaveText(
    '身份已注入当前页面会话',
  );
}

async function openModule(page: Page): Promise<void> {
  await page.getByTestId('e2e-open-module').click();
  await expect(page.locator('[data-route="runtime"]')).toBeVisible();
  await expect(page.locator('[data-testid="runtime-page-host"]')).toHaveAttribute(
    'data-state',
    'ready',
  );
}

async function authFetch(
  page: Page,
  route: string,
  apiKey: string,
  init: { method?: string; body?: unknown; headers?: Record<string, string> } = {},
) {
  return page.evaluate(
    async ({ route, apiKey, departmentId, init }) => {
      const response = await fetch(route, {
        method: init.method ?? 'GET',
        headers: {
          'X-Admin-Api-Key': apiKey,
          'X-Active-Department-Id': departmentId,
          Accept: 'application/json',
          ...(init.body === undefined ? {} : { 'Content-Type': 'application/json' }),
          ...(init.headers ?? {}),
        },
        body: init.body === undefined ? undefined : JSON.stringify(init.body),
      });
      const text = await response.text();
      return {
        status: response.status,
        body: text ? (JSON.parse(text) as unknown) : null,
      };
    },
    { route, apiKey, departmentId, init },
  );
}

function databaseClient(): Client {
  return new Client({
    host: required('E2E_PG_HOST'),
    port: Number(required('E2E_PG_PORT')),
    database: required('E2E_PG_DATABASE'),
    user: required('E2E_PG_USER'),
    password: required('E2E_PG_PASSWORD'),
    ssl: required('E2E_PG_SSL') === '1',
  });
}

async function withDatabase<T>(action: (client: Client) => Promise<T>): Promise<T> {
  const client = databaseClient();
  await client.connect();
  try {
    return await action(client);
  } finally {
    await client.end();
  }
}

test('PC: E2E identity enters published module, creates a draft order, and executes Operation once', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1366, height: 900 });
  await login(page, operatorKey);
  await openModule(page);
  await expect(page.locator('[data-testid="runtime-page-host"]')).toHaveAttribute(
    'data-viewport',
    'pc',
  );

  const customerId = await withDatabase(async (client) => {
    const result = await client.query(
      `SELECT r.id::text AS id
       FROM business.business_record r
       JOIN definition.definition d ON d.id = r.entity_id
       WHERE d.definition_code = 'customer' LIMIT 1`,
    );
    return result.rows[0].id as string;
  });
  const createdOrderId = await withDatabase(async (client) => {
    // Fixture insert: Operation create effects are restricted to scalar/list expression values
    // and cannot build the object-valued money field (sales_order.total_amount). No legacy
    // direct record write endpoint is called (it stays 403 LEGACY_WRITE_DISABLED).
    const result = await client.query(
      `INSERT INTO business.business_record
         (id, application_id, entity_id, definition_version, mapping_version,
          owner_department_id, owner_user_id, created_by, created_at,
          modified_by, modified_at, version, data)
       SELECT $1, d.application_id, d.id, 1, 1, $2, $3, $3, now(), $3, now(), 1, $4::jsonb
       FROM definition.definition d
       WHERE d.definition_type = 'entity' AND d.definition_code = 'sales_order'
       RETURNING id::text AS id`,
      [
        randomUUID(),
        departmentId,
        operatorId,
        JSON.stringify({
          order_no: 'E2E-SO-UI-003',
          customer_id: customerId,
          order_date: '2026-12-28',
          business_status: 'draft',
          total_amount: { amount: '300.00', currency: 'CNY' },
        }),
      ],
    );
    return result.rows[0].id as string;
  });

  await page.locator('[data-action="reload"]').click();
  const orderRow = page.locator('.f9-datalist__row', { hasText: 'E2E-SO-UI-003' });
  await expect(orderRow).toBeVisible();
  await orderRow.locator('.f9-datalist__action', { hasText: '提交订单' }).click();
  const feedback = page.locator(
    '[data-testid="interaction-feedback"][data-interaction-id="submit_order"]',
  );
  await expect(feedback).toHaveAttribute('data-status', 'succeeded');
  const idempotencyKey = await feedback.getAttribute('data-idempotency-key');
  expect(idempotencyKey).toBeTruthy();

  const replay = await authFetch(
    page,
    '/api/v1/runtime/applications/sales_demo/operations/submit_sales_order/execute',
    operatorKey,
    {
      method: 'POST',
      body: {
        operation_version: 1,
        input: { confirm: true },
        target_record_id: createdOrderId,
        idempotency_key: idempotencyKey,
        expected_version: 1,
      },
    },
  );
  expect(replay.status).toBe(200);
  expect((replay.body as { idempotency_replayed: boolean }).idempotency_replayed).toBe(true);

  const state = await withDatabase(async (client) => {
    const result = await client.query(
      `SELECT version, data->>'business_status' AS status
       FROM business.business_record WHERE id = $1`,
      [createdOrderId],
    );
    const executions = await client.query(
      `SELECT count(*)::int AS count FROM operation.execution
       WHERE target_record_id = $1 AND operation_id = 'submit_sales_order'`,
      [createdOrderId],
    );
    return { ...result.rows[0], executions: executions.rows[0].count as number };
  });
  expect(state).toEqual({ version: '2', status: 'submitted', executions: 1 });
});

test('legacy direct record writes stay permanently disabled', async ({ page }) => {
  await login(page, operatorKey);
  const legacyCreate = await authFetch(
    page,
    '/api/v1/runtime/applications/sales_demo/entities/sales_order/records',
    operatorKey,
    {
      method: 'POST',
      body: {
        data: {
          order_no: 'E2E-SO-LEGACY-001',
          customer_id: orderIds[0],
          order_date: '2026-12-28',
          business_status: 'draft',
          total_amount: { amount: '1.00', currency: 'CNY' },
        },
      },
    },
  );
  expect(legacyCreate.status).toBe(403);
  expect((legacyCreate.body as { code: string }).code).toBe('LEGACY_WRITE_DISABLED');
});

test('approval: invalid UI completion is rejected without side effects, then legal claim and complete succeeds', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1280, height: 900 });
  await login(page, managerKey);
  await page.locator('[data-nav="tasks"]').click();
  const row = page.locator(`[data-testid="workflow-task-row"][data-task-id="${taskId}"]`);
  await expect(row).toBeVisible();

  const before = await workflowState();
  await row.locator('[data-input-field="decision"]').fill('approved');
  await row.locator('[data-action="complete"]').click();
  const feedback = page.getByTestId('tasks-feedback');
  await expect(feedback).toHaveAttribute('data-status', '409');
  expect(await workflowState()).toEqual(before);

  await row.locator('[data-action="claim"]').click();
  await expect(row).toHaveAttribute('data-task-status', 'Claimed');
  await row.locator('[data-input-field="decision"]').fill('approved');
  await row.locator('[data-action="complete"]').click();
  await expect(row).toHaveAttribute('data-task-status', 'Completed');

  const completed = await workflowState();
  expect(completed).toEqual({
    taskStatus: 'Completed',
    claimedBy: required('E2E_MANAGER_ID'),
    completedBy: required('E2E_MANAGER_ID'),
    instanceStatus: 'Completed',
    currentStep: 'done',
  });
});

test('forbidden identity cannot read, modify, execute Operation, or advance workflow', async ({
  page,
}) => {
  await login(page, outsiderKey);
  const before = await forbiddenState();
  const read = await authFetch(
    page,
    '/api/v1/runtime/applications/sales_demo/query',
    outsiderKey,
    {
      method: 'POST',
      body: {
        source: { entity_id: 'sales_order' },
        pagination: { mode: 'offset', page: 1, page_size: 20 },
      },
    },
  );
  const uiPublished = await authFetch(
    page,
    '/api/v1/runtime/applications/sales_demo/ui-definitions/e2e_orders',
    outsiderKey,
  );
  const uiMissing = await authFetch(
    page,
    '/api/v1/runtime/applications/sales_demo/ui-definitions/nonexistent_page',
    outsiderKey,
  );
  const operatorMissingPage = await authFetch(
    page,
    '/api/v1/runtime/applications/sales_demo/ui-definitions/nonexistent_page',
    operatorKey,
  );
  const write = await authFetch(
    page,
    '/api/v1/runtime/applications/sales_demo/operations/submit_sales_order/execute',
    outsiderKey,
    {
      method: 'POST',
      body: {
        input: { confirm: true },
        target_record_id: orderIds[0],
        expected_version: 1,
        idempotency_key: 'e2e-forbidden-operation',
      },
    },
  );
  const task = await authFetch(
    page,
    `/api/v1/runtime/workflow-tasks/${forbiddenTaskId}/claim`,
    outsiderKey,
    { method: 'POST' },
  );
  expect([read.status, uiPublished.status, uiMissing.status, operatorMissingPage.status, write.status, task.status]).toEqual([
    403, 403, 403, 403, 403, 403,
  ]);
  for (const denied of [uiPublished, uiMissing]) {
    const body = denied.body as Record<string, unknown>;
    expect(body.code).toBe('APPLICATION_ACCESS_DENIED');
    expect(body).not.toHaveProperty('content');
    expect(body).not.toHaveProperty('content_hash');
    expect(body).not.toHaveProperty('schema_version');
  }
  const missingPageBody = operatorMissingPage.body as Record<string, unknown>;
  expect(missingPageBody.code).toBe('PAGE_ACCESS_DENIED');
  expect(missingPageBody).not.toHaveProperty('content');
  expect(missingPageBody).not.toHaveProperty('content_hash');
  expect(missingPageBody).not.toHaveProperty('schema_version');

  await page.getByTestId('e2e-open-module').click();
  await expect(page.locator('[data-testid="runtime-page-host"]')).toHaveAttribute(
    'data-state',
    'forbidden',
  );
  await expect(page.locator('body')).not.toContainText('E2E-SO-001');
  expect(await forbiddenState()).toEqual(before);
});

test('mobile: E2E module renders cards and keeps Operation interaction usable', async ({
  page,
}) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await login(page, operatorKey);
  await openModule(page);
  await page.locator('[data-viewport-switch="mobile"]').click();
  const host = page.locator('[data-testid="runtime-page-host"]');
  await expect(host).toHaveAttribute('data-viewport', 'mobile');
  await expect(page.locator('.f9-datalist')).toHaveClass(/f9-datalist--(auto|cards)/);
  const card = page.locator('.f9-datalist__card', { hasText: 'E2E-SO-002' });
  await expect(card).toBeVisible();
  await card.locator('.f9-datalist__action', { hasText: '提交订单' }).click();
  await expect(
    page.locator('[data-testid="interaction-feedback"][data-interaction-id="submit_order"]'),
  ).toHaveAttribute('data-status', 'succeeded');
});

async function workflowState() {
  return withDatabase(async (client) => {
    const task = await client.query(
      `SELECT status AS "taskStatus",
              claimed_by::text AS "claimedBy",
              completed_by::text AS "completedBy"
       FROM workflow.human_task WHERE id = $1`,
      [taskId],
    );
    const instance = await client.query(
      `SELECT status AS "instanceStatus", current_step_id AS "currentStep"
       FROM workflow.instance WHERE id = $1`,
      [instanceId],
    );
    return { ...task.rows[0], ...instance.rows[0] };
  });
}

async function forbiddenState() {
  return withDatabase(async (client) => {
    const record = await client.query(
      `SELECT version, data::text AS data FROM business.business_record WHERE id = $1`,
      [orderIds[0]],
    );
    const executions = await client.query(
      `SELECT count(*)::int AS count FROM operation.execution`,
    );
    const task = await client.query(
      `SELECT status, claimed_by::text AS claimed_by, completed_by::text AS completed_by
       FROM workflow.human_task WHERE id = $1`,
      [forbiddenTaskId],
    );
    const instance = await client.query(
      `SELECT status, current_step_id FROM workflow.instance WHERE id = $1`,
      [forbiddenInstanceId],
    );
    return {
      ...record.rows[0],
      executionCount: executions.rows[0].count,
      task: task.rows[0],
      instance: instance.rows[0],
    };
  });
}

test.afterAll(() => {
  void apiUrl;
});
