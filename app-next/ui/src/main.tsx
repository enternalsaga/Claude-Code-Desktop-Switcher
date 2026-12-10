import { render } from 'preact';
import { App } from './shell/App';
import './styles/tokens.css';
import './styles/base.css';
import './styles/shell.css';
import './styles/controls.css';
import './styles/list.css';

render(<App />, document.getElementById('root')!);
