import { StrictMode, useEffect, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import './styles.css';

const tokenKey = 'volt-token';

async function api(path, options = {}) {
  const headers = { ...options.headers };
  if (options.body) headers['Content-Type'] = 'application/json';
  const token = localStorage.getItem(tokenKey);
  if (token) headers.Authorization = `Bearer ${token}`;
  const response = await fetch(path, { ...options, headers });
  if (!response.ok) {
    const body = await response.json().catch(() => ({}));
    throw new Error(body.message ?? body.errors?.Email?.[0] ?? 'Не удалось выполнить запрос.');
  }
  if (response.status === 204) return null;
  return response.json();
}

function App() {
  const [user, setUser] = useState(null);
  const [registerMode, setRegisterMode] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    if (!localStorage.getItem(tokenKey)) return;
    api('/api/users/me').then(setUser).catch(() => localStorage.removeItem(tokenKey));
  }, []);

  async function submit(event) {
    event.preventDefault(); setError('');
    const payload = Object.fromEntries(new FormData(event.currentTarget));
    try {
      const result = await api(registerMode ? '/api/auth/register' : '/api/auth/login', { method: 'POST', body: JSON.stringify(payload) });
      localStorage.setItem(tokenKey, result.token);
      setUser({ email: result.email, displayName: result.displayName });
    } catch (exception) { setError(exception.message); }
  }

  if (user) return <Dashboard user={user} onLogout={() => { localStorage.removeItem(tokenKey); setUser(null); }} />;
  return <AuthForm registerMode={registerMode} error={error} onSubmit={submit} onSwitch={() => setRegisterMode(!registerMode)} />;
}

function AuthForm({ registerMode, error, onSubmit, onSwitch }) {
  return <main className="auth"><section><p className="brand-name">Volt</p><h1>{registerMode ? 'Создать учётную запись' : 'Вход'}</h1><p className="muted">Безопасное рабочее пространство для секретов.</p>
    <form onSubmit={onSubmit}>{registerMode && <label>Имя<input name="displayName" maxLength="80" required /></label>}<label>Email<input type="email" name="email" autoComplete="email" required /></label><label>Пароль<input type="password" name="password" minLength="8" autoComplete={registerMode ? 'new-password' : 'current-password'} required /></label>{error && <p className="error">{error}</p>}<button>{registerMode ? 'Зарегистрироваться' : 'Войти'}</button></form>
    <button className="link" type="button" onClick={onSwitch}>{registerMode ? 'Уже есть учётная запись? Войти' : 'Нет учётной записи? Зарегистрироваться'}</button>
  </section></main>;
}

function Dashboard({ user, onLogout }) {
  const [workspaces, setWorkspaces] = useState([]);
  const [workspaceId, setWorkspaceId] = useState('');
  const [secrets, setSecrets] = useState([]);
  const [secretDetail, setSecretDetail] = useState(null);
  const [readers, setReaders] = useState([]);
  const [audit, setAudit] = useState([]);
  const [selectedSecret, setSelectedSecret] = useState('');
  const [editing, setEditing] = useState(null);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [busy, setBusy] = useState(false);
  const secretRequestId = useRef(0);
  const currentWorkspace = workspaces.find(item => item.id === workspaceId);
  const isOwner = currentWorkspace?.role === 'owner';

  async function refreshWorkspaces(preferred = '') {
    const list = await api('/api/workspaces');
    setWorkspaces(list);
    setWorkspaceId(preferred || (list.some(item => item.id === workspaceId) ? workspaceId : list[0]?.id || ''));
  }

  async function refreshVault(id, role = currentWorkspace?.role) {
    if (!id) { setSecrets([]); setAudit([]); return; }
    const [items, events] = await Promise.all([
      api(`/api/workspaces/${id}/secrets`),
      role === 'owner' ? api(`/api/workspaces/${id}/audit`) : Promise.resolve([])
    ]);
    setSecrets(items); setAudit(events);
  }

  function switchWorkspace(id) {
    secretRequestId.current += 1;
    setWorkspaceId(id);
    setSelectedSecret('');
    setSecretDetail(null);
    setEditing(null);
    setReaders([]);
    setError('');
  }

  async function openSecret(id) {
    const requestId = ++secretRequestId.current;
    setSelectedSecret(id);
    setSecretDetail(null);
    setEditing(null);
    setError('');
    try {
      const detail = await api(`/api/secrets/${id}`);
      if (secretRequestId.current === requestId) setSecretDetail(detail);
    } catch (exception) {
      if (secretRequestId.current === requestId) setError(exception.message);
    }
  }

  useEffect(() => { refreshWorkspaces().catch(exception => setError(exception.message)); }, []);
  useEffect(() => { refreshVault(workspaceId).catch(exception => setError(exception.message)); }, [workspaceId, workspaces]);
  useEffect(() => {
    if (!isOwner || !selectedSecret) { setReaders([]); return; }
    api(`/api/secrets/${selectedSecret}/readers`).then(setReaders).catch(exception => setError(exception.message));
  }, [selectedSecret, isOwner]);

  async function runForm(event, action) {
    event.preventDefault(); setError(''); setNotice(''); setBusy(true);
    const form = event.currentTarget;
    try { await action(Object.fromEntries(new FormData(form))); form.reset(); setNotice('Изменения сохранены.'); }
    catch (exception) { setError(exception.message); }
    finally { setBusy(false); }
  }

  async function createWorkspace(data) {
    const result = await api('/api/workspaces', { method: 'POST', body: JSON.stringify(data) });
    secretRequestId.current += 1;
    setSelectedSecret(''); setSecretDetail(null); setEditing(null); setReaders([]);
    await refreshWorkspaces(result.id);
  }
  async function saveSecret(data) {
    const targetWorkspaceId = editing?.workspaceId;
    if (!targetWorkspaceId || targetWorkspaceId !== workspaceId) {
      throw new Error('Рабочее пространство изменилось. Откройте редактор заново.');
    }
    const path = editing?.id ? `/api/secrets/${editing.id}` : `/api/workspaces/${workspaceId}/secrets`;
    const result = await api(path, { method: editing?.id ? 'PUT' : 'POST', body: JSON.stringify(data) });
    secretRequestId.current += 1;
    setEditing(null); setSelectedSecret(result.id); setSecretDetail(result); await refreshVault(workspaceId);
  }
  async function removeSecret(id) {
    if (!window.confirm('Удалить этот секрет?')) return;
    try { await api(`/api/secrets/${id}`, { method: 'DELETE' }); secretRequestId.current += 1; setSelectedSecret(''); setSecretDetail(null); await refreshVault(workspaceId); setNotice('Секрет удалён.'); }
    catch (exception) { setError(exception.message); }
  }
  async function addReader(data) {
    await api(`/api/secrets/${selectedSecret}/readers`, { method: 'POST', body: JSON.stringify(data) });
    setReaders(await api(`/api/secrets/${selectedSecret}/readers`));
  }
  async function revokeReader(id) {
    try { await api(`/api/secrets/${selectedSecret}/readers/${id}`, { method: 'DELETE' }); setReaders(await api(`/api/secrets/${selectedSecret}/readers`)); }
    catch (exception) { setError(exception.message); }
  }

  const activeSecret = secretDetail?.id === selectedSecret ? secretDetail : null;
  return <main className="dashboard"><header><p className="brand-name">Volt</p><div className="account"><span>{user.displayName || user.email}</span><button className="link logout" onClick={onLogout}>Выйти</button></div></header>
    <div className="app-layout"><aside className="sidebar"><p className="eyebrow">Рабочие пространства</p>
      {workspaces.map(item => <button key={item.id} disabled={busy} className={`workspace-choice ${item.id === workspaceId ? 'active' : ''}`} onClick={() => switchWorkspace(item.id)}>{item.name}<small>{item.role === 'owner' ? 'Владелец' : 'Читатель'}</small></button>)}
      <form className="compact-form" onSubmit={event => runForm(event, createWorkspace)}><label>Новое пространство<input name="name" maxLength="120" required placeholder="Например, Команда" /></label><button disabled={busy}>Создать</button></form>
    </aside>
    <section className="content vault-content"><p className="eyebrow">Хранилище секретов</p><h1>{currentWorkspace?.name || 'Создайте рабочее пространство'}</h1>
      {error && <p className="error banner">{error}</p>}{notice && <p className="notice banner">{notice}</p>}
      {!workspaceId ? <p className="muted">Рабочие пространства и доступные вам секреты появятся здесь.</p> : <div className="vault-grid">
        <section className="panel"><div className="panel-heading"><h2>Секреты</h2>{isOwner && <button className="secondary" onClick={() => setEditing({ workspaceId, name: '', description: '', value: '' })}>Добавить</button>}</div>
          {secrets.length === 0 ? <p className="muted">Пока нет доступных секретов.</p> : <ul className="secret-list">{secrets.map(item => <li key={item.id}><button className={`secret-choice ${item.id === selectedSecret ? 'active' : ''}`} onClick={() => openSecret(item.id)}><strong>{item.name}</strong><small>{item.description || 'Без описания'}</small></button></li>)}</ul>}
        </section>
        <section className="panel secret-panel">{editing ? <><div className="panel-heading"><h2>{editing.id ? 'Изменить секрет' : 'Новый секрет'}</h2><button className="link" onClick={() => setEditing(null)}>Отмена</button></div>
          <form onSubmit={event => runForm(event, saveSecret)}><label>Название<input name="name" required maxLength="120" defaultValue={editing.name} /></label><label>Описание<input name="description" maxLength="1000" defaultValue={editing.description || ''} /></label><label>Значение<textarea name="value" required maxLength="8192" rows="4" defaultValue={editing.value} /></label><button disabled={busy}>Сохранить</button></form>
        </> : activeSecret ? <><div className="panel-heading"><h2>{activeSecret.name}</h2>{isOwner && <div className="actions"><button className="secondary" onClick={() => setEditing({ ...activeSecret, workspaceId })}>Изменить</button><button className="danger" onClick={() => removeSecret(activeSecret.id)}>Удалить</button></div>}</div>
          {activeSecret.description && <p className="muted">{activeSecret.description}</p>}<label>Секрет<input className="secret-value" readOnly value={activeSecret.value} /></label>
          {isOwner && <><div className="divider"/><h3>Доступ читателей</h3><form className="inline-form" onSubmit={event => runForm(event, addReader)}><label>Email пользователя<input name="email" type="email" required placeholder="person@example.com" /></label><button disabled={busy}>Выдать доступ</button></form><ul className="reader-list">{readers.map(item => <li key={item.userId}><span>{item.email}</span><button className="link" onClick={() => revokeReader(item.userId)}>Отозвать</button></li>)}</ul></>}
        </> : <p className="muted">Выберите секрет из списка.</p>}</section>
        {isOwner && <section className="panel audit-panel"><h2>Последние действия</h2>{audit.length === 0 ? <p className="muted">Записей пока нет.</p> : <ul>{audit.slice(0, 12).map(item => <li key={item.id}><span>{auditLabel(item.action)}</span><time>{new Date(item.createdAt).toLocaleString()}</time></li>)}</ul>}</section>}
      </div>}
    </section></div></main>;
}

function auditLabel(action) {
  return ({ 'secret.created': 'Создан секрет', 'secret.read': 'Просмотрен секрет', 'secret.updated': 'Изменён секрет', 'secret.deleted': 'Удалён секрет', 'access.granted': 'Выдан доступ', 'access.revoked': 'Отозван доступ' })[action] || action;
}

createRoot(document.getElementById('root')).render(<StrictMode><App /></StrictMode>);
