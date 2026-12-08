import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './index.css'
import App from './App.tsx'
import { AdminProvider } from './auth/AdminProvider.tsx'
import { msalInstance } from './auth/authConfig.ts'

async function start() {
  if (msalInstance) {
    await msalInstance.initialize()
    const result = await msalInstance.handleRedirectPromise()
    const account = result?.account ?? msalInstance.getAllAccounts()[0]
    if (account) msalInstance.setActiveAccount(account)
  }

  createRoot(document.getElementById('root')!).render(
    <StrictMode>
      <AdminProvider>
        <App />
      </AdminProvider>
    </StrictMode>,
  )
}

void start()
